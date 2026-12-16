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
        string pin, string secret, Func<Func<Guid, Task<(long Generation, Guid ReceiptId)>>, Task> verify)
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
    }

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Wakes the normal worker after the fixture is ready and captures safe state if its receipt does not arrive.</summary>
        /// <remarks>2026-12-16: FR-MCP-188 ac-ImportDoesNotSendExternalAction and ac-RetryDoesNotRepeatEffect,
        /// TR-MCP-FEDERATION-015, TEST-MCP-236. Reuses the production poll cadence and fixture diagnostics.</remarks>
        internal async Task VerifyEffectDeliveryAsync(Func<Func<Guid, Task<(long Generation, Guid ReceiptId)>>, Task> verify,
            FederationProjectRoute route)
        {
            using var diagnostics = new PublicationWorkerDiagnostics();
            Host.Services.GetRequiredService<ILoggerFactory>().AddProvider(diagnostics);
            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();
            try
            {
                await verify(requestId => RequestImmediateSyncAsync(route, requestId));
            }
            catch (TimeoutException exception)
            {
                var state = await DescribeWorkerAsync(diagnostics, () => exception.Message);
                throw new TimeoutException(state, exception);
            }
        }
    }
}