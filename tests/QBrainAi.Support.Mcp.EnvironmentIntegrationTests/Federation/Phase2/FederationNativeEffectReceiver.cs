using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Runs B through the pinned HTTPS and native Dolt paths and observes the real external command boundaries.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 ac-ImportDoesNotSendExternalAction and
    /// ac-RetryDoesNotRepeatEffect, TR-MCP-FEDERATION-015 and TEST-MCP-236. Only the external effect dependencies are observed substitutes.</remarks>
    internal static async Task WithPhase6EffectPollingNodeAsync(FederationProjectRoute route, string receiverConnection,
        FederationNativeCloneRemote remote,
        string pin, string secret, Func<Func<Guid, Task<(long Generation, Guid ReceiptId)>>, Func<string, Task>, Task> verify)
    {
        var dependencies = new ObservedEffectDependencies();
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        await using var receiver = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: new LocalTokenIssuer(), effects: dependencies, settings: settings, externalProject: receiverConnection);
        await receiver.PrepareAsync();

        await receiver.VerifyEffectDeliveryAsync(verify, route);
        Assert.Empty(dependencies.GitHub.ReceivedCalls());
        Assert.Equal(0, dependencies.ApplyCalls);
        Assert.Equal(0, receiver.LegacyOutboundInvocations);
        await receiver.VerifyExplicitExternalEffectAsync(route, dependencies.GitHub);
    }

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Wakes the normal worker after the fixture is ready and captures safe state if its receipt does not arrive.</summary>
        /// <remarks>2026-12-16: FR-MCP-188 ac-ImportDoesNotSendExternalAction and ac-RetryDoesNotRepeatEffect,
        /// TR-MCP-FEDERATION-015, TEST-MCP-236. Reuses the production poll cadence and fixture diagnostics.</remarks>
        internal async Task VerifyEffectDeliveryAsync(
            Func<Func<Guid, Task<(long Generation, Guid ReceiptId)>>, Func<string, Task>, Task> verify,
            FederationProjectRoute route)
        {
            using var diagnostics = new PublicationWorkerDiagnostics();
            Host.Services.GetRequiredService<ILoggerFactory>().AddProvider(diagnostics);
            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();
            try
            {
                await verify(requestId => RequestImmediateSyncAsync(route, requestId),
                    head => VerifyPluginDataReceivedAsync(route, head));
            }
            catch (TimeoutException exception)
            {
                var state = await DescribeWorkerAsync(diagnostics, () => exception.Message);
                throw new TimeoutException(state, exception);
            }
        }

        /// <summary>Separately requests a synthetic external command through the authenticated client and checks its result.</summary>
        /// <remarks>2026-12-17: FR-MCP-188 ac-PluginEffectBoundary, TR-MCP-FEDERATION-015 and TEST-MCP-236.
        /// Only the fixture GitHub dependency handles the outbound call, and only after an explicit authenticated request.</remarks>
        internal async Task VerifyExplicitExternalEffectAsync(FederationProjectRoute route, IGitHubCliService github)
        {
            const string title = "Explicit fixture operation after receiving history";
            const string url = "https://example.invalid/federation-fixture/issues/271";
            const int number = 271;
            var token = TestContext.Current.CancellationToken;
            var command = new QBrainAi.Client.Models.GitHubIssueRequest { Title = title };
            github.CreateIssueAsync(title, null, Arg.Any<CancellationToken>())
                .Returns(new GitHubCreateIssueResult(true, number, url, null));

            using var denied = CreateRequest(HttpMethod.Post, string.Empty);
            denied.RequestUri = new Uri("/qbrainai/gh/issues", UriKind.Relative);
            denied.Headers.Remove("X-Api-Key");
            denied.Content = System.Net.Http.Json.JsonContent.Create(command);
            using var deniedResponse = await Client.SendAsync(denied, token);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, deniedResponse.StatusCode);
            Assert.Empty(github.ReceivedCalls());

            using var authorized = CreateRequest(HttpMethod.Post, string.Empty, subject: route.OwnerSubjectId);
            var client = new QBrainAi.Client.QBrainAiClient(Client, new QBrainAi.Client.QBrainAiClientOptions
            {
                BaseUrl = Client.BaseAddress!,
                WorkspacePath = authorized.Headers.GetValues("X-Workspace-Path").Single(),
                BearerToken = authorized.Headers.Authorization?.Parameter,
            });
            var repl = new QBrainAi.Repl.Core.GenericClientPassthrough(client);
            var arguments = new Dictionary<string, object?> { ["request"] = command };
            var result = Assert.IsType<QBrainAi.Client.Models.GitHubCreateIssueResult>(await repl.InvokeAsync(
                "github", nameof(QBrainAi.Client.GitHubClient.CreateIssueAsync), arguments, token));

            Assert.Equal((number, url), (result.Number, result.Url));
            Assert.Single(github.ReceivedCalls());
            await github.Received(1).CreateIssueAsync(title, null, Arg.Any<CancellationToken>());
        }

        /// <summary>Reads synchronization success through the typed client used by the installed wrappers.</summary>
        /// <remarks>2026-12-17: FR-MCP-188 ac-PluginEffectBoundary, TR-MCP-FEDERATION-015 and TEST-MCP-236.
        /// The outer fixture pins the branch head and independently observes the external dispatch boundary.</remarks>
        private async Task VerifyPluginDataReceivedAsync(FederationProjectRoute route, string head)
        {
            using var request = CreateRequest(HttpMethod.Get, string.Empty, subject: route.OwnerSubjectId);
            var client = new QBrainAi.Client.QBrainAiClient(Client, new QBrainAi.Client.QBrainAiClientOptions
            {
                BaseUrl = Client.BaseAddress!,
                WorkspacePath = request.Headers.GetValues("X-Workspace-Path").Single(),
                BearerToken = request.Headers.Authorization?.Parameter,
            });
            var repl = new QBrainAi.Repl.Core.GenericClientPassthrough(client);
            var arguments = new Dictionary<string, object?>
            {
                ["projectId"] = route.ProjectId.ToString("D"),
                ["branch"] = route.Branch,
            };
            var result = Assert.IsType<QBrainAi.Client.Models.FederationProjectBranchStatus>(await repl.InvokeAsync(
                "federation", nameof(QBrainAi.Client.FederationClient.GetProjectBranchStatusAsync),
                arguments, TestContext.Current.CancellationToken));

            Assert.Equal((route.ProjectId, route.Branch, head), (result.ProjectId, result.Branch, result.LocalHead));
            Assert.Equal("data_received", result.SyncOutcome);
            Assert.Equal(head, result.DataReceivedHead);
            Assert.Equal(0, result.ExternalOperationsExecuted);
        }
    }
}