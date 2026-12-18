using System.Text.Json;
using QBrainAi.Client;
using QBrainAi.Client.Models;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Runs every pinned wrapper through the same native ownership sequence in an independent project.</summary>
    /// <remarks>2026-12-18: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    internal static async Task VerifyInstalledOwnershipAsync(string script)
    {
        string[] layouts = ["claude-code", "claude-cowork", "cline", "cline-v2", "codex", "copilot", "grok-bot", "grok", "opencode"];
        var selected = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_PHASE7_PROJECT_OWNERSHIP_LAYOUT");
        Assert.True(selected is null || layouts.Contains(selected, StringComparer.Ordinal));
        var results = new List<JsonElement>();
        foreach (var layout in layouts.Where(candidate => selected is null || candidate == selected))
        {
            var issuer = new LocalTokenIssuer();
            var clock = new LeaseClock();
            await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy", clock, editingSession: null, issuer: issuer, exposeWrapperFixture: true);
            await node.PrepareAsync();
            results.Add(await node.VerifyInstalledOwnershipCoreAsync(script, layout, issuer, clock));
        }

        Assert.Equal(selected is null ? layouts.Length : 1, results.Count);
        TestContext.Current.TestOutputHelper?.WriteLine(JsonSerializer.Serialize(results));
    }

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Verifies exact fences, feature selection, role denial, and preservation of native main state.</summary>
        /// <remarks>2026-12-18: TEST-MCP-237. The reviewed working set and public head are observed independently of the wrapper.</remarks>
        internal async Task<JsonElement> VerifyInstalledOwnershipCoreAsync(string script, string layout, LocalTokenIssuer tokenIssuer, LeaseClock clock)
        {
            var ct = TestContext.Current.CancellationToken;
            await WriteInstalledWrapperMarkerAsync();
            var actor = Route.OwnerSubjectId;
            var ordinaryToken = tokenIssuer.Issue(actor);
            var native = Assert.IsType<LocalProjectDoltFixture>(_dolt);
            var initialHeads = native.ReadNativeHeads();
            var client = new FederationClient(Client, new QBrainAiClientOptions
            {
                BaseUrl = Client.BaseAddress!,
                WorkspacePath = _workspace,
                BearerToken = ordinaryToken,
            });
            var feature = await client.CreateProjectBranchAsync(Route.ProjectId,
                new FederationBranchCreate(Guid.NewGuid(), "main", initialHeads.Local, "feature"), ct);
            Assert.Equal(initialHeads.Local, feature.Head);

            var incumbent = await RequestTransportEditLeaseAsync(actor, "agent1", Guid.NewGuid());
            for (var fence = 2; fence <= 4; fence++)
            {
                clock.Set(incumbent.ExpiresUtc);
                incumbent = await RequestTransportEditLeaseAsync(actor, "agent1", Guid.NewGuid());
                Assert.Equal(fence, incumbent.LeaseFence);
            }

            SeedBranchDraft();
            var draftRoot = WorkingRoot;
            var ordinaryHome = await WriteInstalledWrapperSessionAsync("ordinary", ordinaryToken);
            var owned = await RunInstalledWrapperProbeAsync(script, ordinaryHome, "-Mode", "Owned",
                "-Layout", layout, "-ExpectedHead", initialHeads.Local, "-ExpectedRoot", draftRoot);
            var mainBefore = await Leases.ReadAsync(Route.Scope, ct);
            Assert.NotNull(mainBefore);
            Assert.Equal(("agent1", 4L), (mainBefore.OwnerSessionId, mainBefore.Fence));
            Assert.Equal(initialHeads, native.ReadNativeHeads());
            Assert.Equal(draftRoot, WorkingRoot);

            clock.Set(incumbent.ExpiresUtc);
            var adminHome = await WriteInstalledWrapperSessionAsync("admin", tokenIssuer.Issue(actor, admin: true));
            var transferred = await RunInstalledWrapperProbeAsync(script, adminHome, "-Mode", "Expired",
                "-Layout", layout, "-ExpectedHead", initialHeads.Local, "-ExpectedRoot", draftRoot);
            var mainAfter = await Leases.ReadAsync(Route.Scope, ct);
            Assert.NotNull(mainAfter);
            Assert.Equal(("agent2", 5L), (mainAfter.OwnerSessionId, mainAfter.Fence));
            Assert.Equal(initialHeads, native.ReadNativeHeads());
            Assert.Equal(draftRoot, WorkingRoot);
            Assert.Equal(0, LegacyOutboundInvocations);
            return JsonSerializer.SerializeToElement(new { layout, owned, transferred, mainBefore.Fence, NextFence = mainAfter.Fence });
        }
    }
}

/// <summary>Runs exact installed-wrapper editing ownership when a private launcher inventory is supplied.</summary>
/// <remarks>2026-12-18: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
public sealed class FederationInstalledWrapperOwnershipTests
{
    /// <summary>Retains the ordinary native ownership test when running the platform's standard cumulative suite.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task OwnershipSurvivesExplicitFencedTakeover()
    {
        var script = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_PHASE7_PROJECT_OWNERSHIP_PROBE");
        if (!string.IsNullOrWhiteSpace(script))
        {
            await FederationLocalExecutionBindingTests.VerifyInstalledOwnershipAsync(script);
            return;
        }

        await new FederationLocalExecutionBindingTests().ReviewedTakeoverPreservesDraftAndRejectsStaleReview();
    }
}
