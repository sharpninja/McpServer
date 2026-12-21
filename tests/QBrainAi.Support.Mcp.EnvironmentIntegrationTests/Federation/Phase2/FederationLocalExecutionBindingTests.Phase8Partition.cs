using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Keeps a real Atlas node worker alive across loss and restoration of the hub link.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174 ac-NodeWorksWithHubUnavailable,
    /// FR-MCP-175 ac-VersionCommitTriggersSync, FR-MCP-178 ac-ThreeWriterCleanConvergence, TEST-MCP-222/223/226.</remarks>
    internal static async Task<T> WithPhase8PartitionPeerAsync<T>(
        FederationProjectRoute route, string connection, FederationNativeCloneRemote remote, string pin, string secret,
        Func<Phase8PartitionPeer, Task<T>> work)
    {
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        await using var node = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: new LocalTokenIssuer(), settings: settings, externalProject: connection);
        await node.PrepareAsync();
        return await work(new(node.CommitPhase8LocalTodoAsync, node.WaitForPhase8MergeAsync, node.VerifyPhase8PendingAsync,
            node.ObservePhase8PublicationAsync));
    }

    /// <summary>Exposes ordinary business writes, local pending evidence, and worker-driven integration.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174/175/178, TEST-MCP-222/223/226.</remarks>
    internal sealed record Phase8PartitionPeer(
        Func<string, string, string, Guid, Task<FederationPublicationIntent>> Commit,
        Func<Func<CancellationToken, Task<FederationHubPublicationReceipt?>>, Task<FederationHubPublicationReceipt>> Merge,
        Func<FederationPublicationIntent, Task> VerifyPending,
        Func<FederationPublicationIntent, Task> WaitForPublication);

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Applies a normal authenticated Todo write locally before explicitly committing the same draft.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174 ac-OfflineLocalReadAfterWrite and
        /// FR-MCP-175 ac-SaveDoesNotPublish, TEST-MCP-222/223. The HTTP write must finish synchronously.</remarks>
        internal async Task<FederationPublicationIntent> CommitPhase8LocalTodoAsync(
            string id, string title, string baseline, Guid requestId)
        {
            var lease = await RequestTransportEditLeaseAsync(Route.OwnerSubjectId, Route.OwnerSubjectId, Guid.NewGuid());
            _editToken = new(lease.SessionId, lease.LeaseFence);
            try
            {
                var write = new LocalEdit(Route.NodeId, Route.ProjectId, Route.Branch, Route.OwnerSubjectId, id, title);
                Assert.Equal((int)HttpStatusCode.OK, await EditAsync(write));
                Assert.Equal(title, await ReadTitleAsync(write));
                var draft = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
                Assert.Equal(baseline, draft.Head);
                Assert.True(draft.Dirty);

                using var request = CommitHttpRequest(HttpMethod.Post, "branches/main/commits");
                request.Content = JsonContent.Create(new FederationLocalCommitRequest(requestId, draft.Head,
                    draft.WorkingSet, lease.LeaseFence, Route.OwnerSubjectId, "Commit Atlas availability case"));
                using var response = await Client.SendAsync(request, CommitToken);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                var body = await RequireCommitSuccessAsync(response);
                var head = Assert.IsType<string>(body.GetProperty("commitHash").GetString());
                var intent = await CommitHistory.ReadPublicationIntentAsync(Route, requestId, CommitToken);
                Assert.Equal((requestId, head, Route.OwnerSubjectId, false),
                    (intent.RequestId, intent.Head, intent.Actor, intent.IncomingIntegration));
                return intent;
            }
            finally
            {
                await ReleaseTransportEditLeaseAsync(Route.OwnerSubjectId, lease.ToBranchSession(), Guid.NewGuid());
                _editToken = null;
            }
        }

        /// <summary>Verifies the authored commit and its unacknowledged durable intent before restoring a link.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-175 ac-VersionCommitTriggersSync, TEST-MCP-223.</remarks>
        internal async Task VerifyPhase8PendingAsync(FederationPublicationIntent intent)
        {
            var stored = await CommitHistory.ReadPublicationIntentAsync(Route, intent.RequestId, CommitToken);
            Assert.Equal(intent, stored);
            var current = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            Assert.Equal((intent.Head, false), (current.Head, current.Dirty));
            var intents = Host.Services.GetRequiredService<FederationCommitIntentStore>();
            Assert.False(await intents.IsAcknowledgedAsync(intent, CommitToken));
        }

        /// <summary>Wakes the existing worker and witnesses its locally acknowledged integration commit.</summary>
        /// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-178 ac-ConcurrentPublishPreservesBothHistories, TEST-MCP-226.</remarks>
        internal Task<FederationHubPublicationReceipt> WaitForPhase8MergeAsync(
            Func<CancellationToken, Task<FederationHubPublicationReceipt?>> readReceipt) =>
            ObservePhase8MergePublicationAsync(readReceipt);
    }
}
