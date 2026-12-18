using System.Text.Json;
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
            var typed = new FederationClient(Client, new QBrainAiClientOptions
            {
                BaseUrl = Client.BaseAddress!,
                WorkspacePath = _workspace,
                BearerToken = bearer,
            });
            var result = await typed.CommitBranchAsync(session, commit, CommitToken);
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
                    var observed = await RunInstalledWrapperProbeAsync(script, home, "-Cache", Path.Combine(home, "cache-" + layout),
                        "-Layout", layout, "-Operation", "Commit", "-TypedArguments", arguments);
                    Assert.Equal("result", observed.GetProperty("type").GetString());
                    Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web),
                        observed.GetProperty("result")));
                    Assert.Equal(after, CommitNative.ReadNativeHeads());
                    TestContext.Current.TestOutputHelper?.WriteLine(JsonSerializer.Serialize(new
                    {
                        fixture = "R1",
                        layout,
                        agent = observed.GetProperty("agent").GetString(),
                        commit.RequestId,
                        result,
                        nativeHeadsUnchangedOnReplay = true,
                    }));
                }
                Assert.Equal(0, LegacyOutboundInvocations);
            }
        }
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