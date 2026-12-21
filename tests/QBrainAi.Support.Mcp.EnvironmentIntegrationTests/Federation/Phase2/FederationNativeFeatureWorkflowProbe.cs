using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Client;
using QBrainAi.Client.Models;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Uses the ordinary signed-in branch client and reads both session routes from the real host.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-177, TR-MCP-FEDERATION-004,
    /// TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    internal static async Task<(string Head, string EditBranch, string OtherBranch)> SelectPhase8FeatureAsync(
        FederationProjectRoute route, string connection, string branch)
    {
        var issuer = new LocalTokenIssuer($"fed.project.{route.ProjectId:D}.read fed.project.{route.ProjectId:D}.publish");
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: issuer, settings: NativeProjectSettings(route), externalProject: connection);
        await node.PrepareAsync();
        return await node.ObserveFeatureSelectionAsync(branch, issuer.Issue(route.OwnerSubjectId));
    }

    /// <summary>Submits stale and refreshed reviewed heads through the signed-in merge endpoint.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-177 ac-BranchMergeRequiresExpectedHeads,
    /// TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
    internal static async Task<(string Head, Guid Request, int RefusalStatus, string RefusalCode)> MergePhase8FeatureAsync(
        FederationProjectRoute route, string connection, string branch, string baseline, string stale, string current,
        Func<Task> verifyRefusal)
    {
        var issuer = new LocalTokenIssuer($"fed.project.{route.ProjectId:D}.read fed.project.{route.ProjectId:D}.publish");
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: issuer, settings: NativeProjectSettings(route), externalProject: connection);
        await node.PrepareAsync();
        return await node.ObserveDeliberateFeatureMergeAsync(
            branch, baseline, stale, current, issuer.Issue(route.OwnerSubjectId), verifyRefusal);
    }

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Observes the exact selection with the active editor's fence and an unrelated session.</summary>
        /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
        internal async Task<(string Head, string EditBranch, string OtherBranch)> ObserveFeatureSelectionAsync(
            string branch, string bearer)
        {
            const string sessionId = "phase8-feature-editor";
            var client = CreateFeatureWorkflowClient(bearer);
            var lease = await client.RequestEditLeaseAsync(Route.ProjectId, branch, sessionId, Guid.NewGuid(), CommitToken);
            var session = lease.ToBranchSession();
            try
            {
                var selected = await client.RevalidateBranchSessionAsync(session, CommitToken);
                var selections = Host.Services.GetRequiredService<FederationBranchSelection>();
                return (selected.Head,
                    selections.Resolve(Route, Route.OwnerSubjectId, sessionId).Branch,
                    selections.Resolve(Route, Route.OwnerSubjectId, "phase8-unrelated-session").Branch);
            }
            finally
            {
                await client.ReleaseEditLeaseAsync(session, Guid.NewGuid(), CommitToken);
            }
        }

        /// <summary>Reads the stale reply and delivers the authorized replacement preview only after the refusal readback.</summary>
        /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
        internal async Task<(string Head, Guid Request, int RefusalStatus, string RefusalCode)> ObserveDeliberateFeatureMergeAsync(
            string branch, string baseline, string stale, string current, string bearer, Func<Task> verifyRefusal)
        {
            var client = CreateFeatureWorkflowClient(bearer);
            var lease = await client.RequestEditLeaseAsync(Route.ProjectId, Route.Branch, "phase8-hub-reviewer", Guid.NewGuid(), CommitToken);
            var session = lease.ToBranchSession();
            try
            {
                var refused = await Assert.ThrowsAsync<McpConflictException>(() => client.MergeProjectBranchesAsync(session,
                    new(Guid.NewGuid(), branch, stale, baseline, "Merge stale review"), CommitToken));
                await verifyRefusal();
                var request = Guid.NewGuid();
                var merged = await client.MergeProjectBranchesAsync(session,
                    new(request, branch, current, baseline, "Merge reviewed feature"), CommitToken);
                Assert.Equal("committed_locally", merged.PublicationState);
                return (merged.CommitHash, request, refused.StatusCode, Assert.IsType<string>(refused.ErrorCode));
            }
            finally
            {
                await client.ReleaseEditLeaseAsync(session, Guid.NewGuid(), CommitToken);
            }
        }

        /// <summary>Uses the fixture host and its signed-in project identity.</summary>
        /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
        private FederationClient CreateFeatureWorkflowClient(string bearer) => new(Client, new QBrainAiClientOptions
        {
            BaseUrl = Client.BaseAddress!,
            WorkspacePath = Route.LocalPath,
            BearerToken = bearer,
        });
    }
}
