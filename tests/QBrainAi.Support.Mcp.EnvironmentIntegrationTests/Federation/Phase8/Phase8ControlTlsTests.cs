using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Exercises the production node control client against an owned TLS endpoint.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-002, FR-MCP-185 ac-UnknownCertificatePinRejected,
/// TR-MCP-FEDERATION-012 and TEST-MCP-233. Proves no grant request or bearer reaches a refused peer.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8ControlTlsTests
{
    /// <summary>Requires the good origin to work and each bad certificate identity to fail before HTTP.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PinnedControlRefusesUnexpectedCertificateIdentityBeforeSendingCredentials(bool wrongName)
    {
        const string fixtureToken = "phase8-tls-fixture-token";
        var cancellation = TestContext.Current.CancellationToken;
        var route = new FederationProjectRoute(Guid.NewGuid(), "fixture-node", "fixture-owner",
            Path.GetTempPath(), "atlas", "main", "Server=127.0.0.1;Database=unused");
        var epoch = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var receiptId = Guid.NewGuid();
        var requests = 0;
        var bearingToken = 0;
        using var certificate = FederationHubIdentityBindingTests.CreateCertificate();
        using var otherCertificate = FederationHubIdentityBindingTests.CreateCertificate();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(server =>
            server.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(certificate)));
        await using var hub = builder.Build();
        hub.Use(async (context, next) =>
        {
            Interlocked.Increment(ref requests);
            if (context.Request.Headers.Authorization == $"Bearer {fixtureToken}")
                Interlocked.Increment(ref bearingToken);
            await next(context);
        });
        hub.MapPost("/connect/token", () => Results.Json(new FederationNodeGrant(fixtureToken, "Bearer"),
            FederationNodeGrantJsonContext.Default.FederationNodeGrant));
        hub.MapPost("/qbrainai/federation/control/poll", () => Results.Json(new FederationSyncPoll(epoch, []),
            FederationSyncJsonContext.Default.FederationSyncPoll));
        hub.MapPost("/qbrainai/federation/control/request", () =>
            Results.Json(new FederationSyncOperationReceipt(requestId, receiptId, epoch, 1, 1, null, "requested"),
                FederationSyncJsonContext.Default.FederationSyncOperationReceipt));
        await hub.StartAsync(cancellation);

        var origin = new Uri(hub.Urls.Single());
        var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"Mcp:Federation:NodeCredentials:{route.NodeId}"] = "disposable-fixture-credential",
            })
            .Build();
        using (var trusted = new FederationNodeControlClient(new FederationOptions
        {
            HubGatewayOrigin = origin.AbsoluteUri,
            HubGatewayCertificateSha256 = pin,
        }, settings))
        {
            var receipt = await trusted.RequestSyncAsync(route, requestId, cancellation);
            Assert.Equal(receiptId, receipt.ReceiptId);
        }

        Assert.Equal(3, Volatile.Read(ref requests));
        Assert.Equal(2, Volatile.Read(ref bearingToken));
        var wrongOrigin = wrongName ? new UriBuilder(origin) { Host = "localhost" }.Uri : origin;
        var expectedPin = wrongName ? pin : otherCertificate.GetCertHashString(HashAlgorithmName.SHA256);
        using var refused = new FederationNodeControlClient(new FederationOptions
        {
            HubGatewayOrigin = wrongOrigin.AbsoluteUri,
            HubGatewayCertificateSha256 = expectedPin,
        }, settings);
        var rejection = await Assert.ThrowsAsync<FederationHistoryException>(
            () => refused.RequestSyncAsync(route, requestId, cancellation));
        Assert.Equal("tls_peer_untrusted", rejection.Code);
        Assert.Equal(3, Volatile.Read(ref requests));
        Assert.Equal(2, Volatile.Read(ref bearingToken));
    }
}
