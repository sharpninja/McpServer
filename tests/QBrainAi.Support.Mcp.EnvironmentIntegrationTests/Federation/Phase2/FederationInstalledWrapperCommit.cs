using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Client;
using QBrainAi.Client.Models;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase4;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Compares an installed replay with the typed client against the same native authored commit.</summary>
    /// <remarks>2026-12-18: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
    internal static async Task VerifyInstalledCommitAsync()
    {
        var script = Environment.GetEnvironmentVariable(InstalledDiagnosticWrapper.ScriptVariable);
        const string subject = "agent-1";
        var clock = new LeaseClock();
        var issuer = new LocalTokenIssuer();
        await using var probe = new NativeLocalExecutionProbe("LG", "LocalProxy", clock, subject, issuer,
            settings: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Mcp:Federation:Projects:0:OwnerSubjectId"] = subject,
                ["Mcp:Federation:Projects:0:SchemaVersion"] = "phase3",
            },
            exposeWrapperFixture: !string.IsNullOrWhiteSpace(script));
        await probe.PrepareAsync();
        await probe.PrepareCommitAssertionsAsync(clock);
        await probe.VerifyInstalledCommitCoreAsync(script, issuer.Issue(subject));
    }

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Commits exactly once through the typed client and checks native heads after every replay.</summary>
        /// <remarks>2026-12-18: TEST-MCP-231 R1. Reviews the real working root and sends the current fenced lease.</remarks>
        internal async Task VerifyInstalledCommitCoreAsync(string? script, string bearer)
        {
            await SaveAsync("Wrapper parity authored commit");
            var before = CommitNative.ReadNativeHeads();
            var preview = await CommitHistory.PreviewAsync(Route, CommitToken);
            var lease = Assert.IsType<FederationBranchEditToken>(_editToken);
            var session = new FederationBranchSession(Route.ProjectId, Route.Branch, lease.SessionId, lease.Fence);
            var commit = new FederationBranchCommit(FederationCommitContract.RequestId, preview.Head, preview.WorkingSet,
                Route.OwnerSubjectId, "Wrapper parity authored commit");
            var typed = CreateHistoryParityClient(bearer, FederationAgentSource.Codex);
            var beforeAudit = await ReadHistoryParityAuditAsync();
            var result = await typed.CommitBranchAsync(session, commit, CommitToken);
            await ReadNewHistoryParityAuditAsync(beforeAudit, FederationAgentSource.Codex, commit.RequestId, reviewId: null);
            var after = CommitNative.ReadNativeHeads();
            Assert.Equal((1, Route.ProjectId, Route.Branch, after.Local, "committed_locally"),
                (result.ContractVersion, result.ProjectId, result.Branch, result.CommitHash, result.PublicationState));
            Assert.NotEqual(before.Local, after.Local);
            Assert.Equal(before.Remote, after.Remote);
            Assert.Equal(result, await typed.CommitBranchAsync(session, commit, CommitToken));
            Assert.Equal(after, CommitNative.ReadNativeHeads());

            if (!string.IsNullOrWhiteSpace(script))
            {
                await WriteInstalledWrapperMarkerAsync();
                var home = await WriteInstalledWrapperSessionAsync("commit-parity", bearer);
                var arguments = JsonSerializer.Serialize(new { session, commit }, JsonSerializerOptions.Web);
                foreach (var layout in InstalledDiagnosticWrapper.SelectLayouts())
                {
                    var source = HistoryParitySource(layout);
                    beforeAudit = await ReadHistoryParityAuditAsync();
                    Assert.Equal(result, await CreateHistoryParityClient(bearer, source).CommitBranchAsync(session, commit, CommitToken));
                    var typedAudit = await ReadNewHistoryParityAuditAsync(beforeAudit, source, commit.RequestId, reviewId: null);
                    beforeAudit = await ReadHistoryParityAuditAsync();
                    var observed = await RunInstalledWrapperProbeAsync(script, home, "-Cache", Path.Combine(home, "cache-" + layout),
                        "-Layout", layout, "-Operation", "Commit", "-TypedArguments", arguments);
                    Assert.Equal("result", observed.GetProperty("type").GetString());
                    Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web),
                        observed.GetProperty("result")));
                    Assert.Equal(after, CommitNative.ReadNativeHeads());
                    var wrapperAudit = await ReadNewHistoryParityAuditAsync(beforeAudit, source, commit.RequestId, reviewId: null);
                    Assert.Equal(typedAudit, wrapperAudit);
                    TestContext.Current.TestOutputHelper?.WriteLine(JsonSerializer.Serialize(new
                    {
                        fixture = "R1",
                        layout,
                        agent = wrapperAudit.Agent,
                        actor = wrapperAudit.Actor,
                        commit.RequestId,
                        result,
                        nativeHeadsUnchangedOnReplay = true,
                    }));
                }
                Assert.Equal(0, LegacyOutboundInvocations);
            }
        }

        /// <summary>Creates the typed comparison client with the independently expected layout source.</summary>
        /// <remarks>2026-12-19: TEST-MCP-231 ac-EveryPluginUsesSameContract, R1 and R2.</remarks>
        private FederationClient CreateHistoryParityClient(string bearer, FederationAgentSource source) =>
            new(Client, new QBrainAiClientOptions
            {
                BaseUrl = Client.BaseAddress!,
                WorkspacePath = _workspace,
                BearerToken = bearer,
                FederationAgent = source,
            });

        /// <summary>Reads the existing control ledger before or after a single invocation.</summary>
        /// <remarks>2026-12-19: TEST-MCP-231 ac-EveryPluginUsesSameContract, R1 and R2.</remarks>
        private Task<IReadOnlyList<FederationAuditRecord>> ReadHistoryParityAuditAsync() =>
            Host.Services.GetRequiredService<FederationAuditLedger>()
                .ReadHistoricalAsync(Route.ProjectId, Route.NodeId, CommitToken);

        /// <summary>Checks fresh server-side evidence for the exact request and returns its normalized identity.</summary>
        /// <remarks>2026-12-19: TEST-MCP-231 ac-EveryPluginUsesSameContract, R1 and R2.
        /// The expected source is independent of the wrapper output and a preceding typed record cannot satisfy this check.</remarks>
        private async Task<(string Actor, string Agent)> ReadNewHistoryParityAuditAsync(
            IReadOnlyList<FederationAuditRecord> before, FederationAgentSource source, Guid requestId, Guid? reviewId)
        {
            var previous = before.Select(item => item.RecordId).ToHashSet();
            var after = await ReadHistoryParityAuditAsync();
            var record = Assert.Single(after, item => item.Action == "history_invoked" && !previous.Contains(item.RecordId));
            Assert.True(record.OriginSequence > 0);
            Assert.Equal((Route.ProjectId, Route.NodeId, Route.OwnerSubjectId), (record.ProjectId, record.OriginNodeId, record.Actor));
            Assert.Equal((reviewId is null ? "commit" : "review", (reviewId ?? requestId).ToString("D")),
                (record.EntityKind, record.EntityId));
            Assert.Equal(FederationAuditRecord.HashPayload(record.Payload), record.PayloadHash);
            using var payload = JsonDocument.Parse(record.Payload);
            var invocation = payload.RootElement;
            Assert.Equal(Route.Branch, invocation.GetProperty("branch").GetString());
            Assert.Equal(requestId, invocation.GetProperty("requestId").GetGuid());
            Assert.Equal(reviewId, invocation.GetProperty("reviewId").ValueKind == JsonValueKind.Null
                ? null : invocation.GetProperty("reviewId").GetGuid());
            var agent = Assert.IsType<string>(invocation.GetProperty("agentSource").GetString());
            Assert.Equal(source.ToString(), agent);
            return (record.Actor, agent);
        }

        /// <summary>Names the typed source expected for each installed layout independently of its output.</summary>
        /// <remarks>2026-12-19: TEST-MCP-231 ac-EveryPluginUsesSameContract. Both Cline layouts use the same declared source.</remarks>
        private static FederationAgentSource HistoryParitySource(string layout) => layout switch
        {
            "claude-code" => FederationAgentSource.ClaudeCode,
            "claude-cowork" => FederationAgentSource.ClaudeCowork,
            "cline" or "cline-v2" => FederationAgentSource.Cline,
            "codex" => FederationAgentSource.Codex,
            "copilot" => FederationAgentSource.Copilot,
            "grok-bot" => FederationAgentSource.GrokBot,
            "grok" => FederationAgentSource.GrokCode,
            "opencode" => FederationAgentSource.OpenCode,
            _ => throw new ArgumentOutOfRangeException(nameof(layout)),
        };
    }
}

/// <summary>Checks the exact native authored commit and the installed wrapper's idempotent replay.</summary>
/// <remarks>2026-12-18: FR-MCP-183 ac-EveryPluginUsesSameContract and TEST-MCP-231.</remarks>
[Trait("Category", "Integration")]
public sealed class FederationInstalledWrapperCommitTests
{
    /// <summary>Replays the original fenced commit and checks the result against the native branch.</summary>
    [Fact]
    public Task InstalledCommitReplayMatchesTypedClient() => FederationLocalExecutionBindingTests.VerifyInstalledCommitAsync();
}