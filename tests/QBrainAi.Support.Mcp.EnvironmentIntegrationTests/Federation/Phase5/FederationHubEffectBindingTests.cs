using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationEffectHistoryContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

public sealed partial class FederationHubIdentityBindingTests
{
    /// <summary>Stages the already-delivered GitHub result on a real published commit before B can receive it.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 ac-ImportDoesNotSendExternalAction,
    /// TR-MCP-FEDERATION-015 and TEST-MCP-236. This seeds fixture history without performing an external operation.</remarks>
    private static async Task<string> WritePublishedEffectFixtureAsync(string connection, CancellationToken cancellationToken)
    {
        await using var database = new MySqlConnection(connection);
        await database.OpenAsync(cancellationToken);
        await using var change = database.CreateCommand();
        change.CommandText = "UPDATE TodoItems SET Done=1, DoneSummary=@result, `Reference`=@effect WHERE Id='T1'";
        change.Parameters.AddWithValue("@result", Input.Result);
        change.Parameters.AddWithValue("@effect", Input.EffectId);
        Assert.Equal(1, await change.ExecuteNonQueryAsync(cancellationToken));
        await RunPublicationFixtureSqlAsync(connection, "CALL DOLT_COMMIT('-Am', 'fixture A1: stored external result')", cancellationToken);
        return await ReadHeadAsync(connection, "main", cancellationToken);
    }

    /// <summary>Observes B accepting A1, then waits for ten independent sync receipts while tracking durable history and effect data.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 ac-ImportDoesNotSendExternalAction and
    /// ac-RetryDoesNotRepeatEffect, TR-MCP-FEDERATION-015 and TEST-MCP-236.
    /// 2026-12-16: Allows for disposable receiver startup under load and reports the final durable receipt on timeout.</remarks>
    private static async Task VerifyOrdinaryEffectReceiverAsync(FederationProjectRoute route, string senderNode,
        string receiverConnection, string acceptedHead, string initialHead, FederationNativeCloneRemote remote, string pin, string receiverSecret,
        FederationHubEnrollmentStore enrollment, McpDatabaseProviderOptions controlProvider, FederationAuditLedger ledger,
        HttpClient client, string senderAuditToken,
        CancellationToken cancellationToken)
    {
        Assert.NotEqual(initialHead, acceptedHead);
        Assert.Equal(initialHead, await ReadHeadAsync(receiverConnection, route.Branch, cancellationToken));
        var poll = await enrollment.PollAsync(route.ProjectId, route.Branch, route.NodeId, route.OwnerSubjectId, cancellationToken);
        var pending = Assert.Single(poll.Subscriptions);
        var hubEpoch = poll.HubEpoch.ToString("D");
        Assert.Equal(acceptedHead, pending.PublishedHead);
        Assert.Null(pending.AcceptedHead);

        var effectIdentity = Guid.Parse("67d2095e-b907-4ba3-a006-68c883903611");
        var effectPayload = JsonSerializer.Serialize(new { commit = acceptedHead, effect = Input.EffectId, result = Input.Result });
        var effectRecord = new FederationAuditRecord(senderNode, effectIdentity, route.ProjectId, "ExternalEffect", Input.EffectId,
            1L, DateTimeOffset.UnixEpoch.AddDays(1), "fixture-origin", Input.Operation, 1,
            FederationAuditRecord.HashPayload(effectPayload), effectPayload);
        var auditRequest = new FederationAuditBatchRequest(Guid.NewGuid(), route.ProjectId, [effectRecord]);

        async Task DeliverAuditAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/qbrainai/federation/audit/batches")
            {
                Content = JsonContent.Create(auditRequest, FederationAuditJsonContext.Default.FederationAuditBatchRequest),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", senderAuditToken);
            using var response = await client.SendAsync(request, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var accepted = Assert.IsType<FederationAuditBatchResponse>(await response.Content.ReadFromJsonAsync(
                FederationAuditJsonContext.Default.FederationAuditBatchResponse, cancellationToken));
            Assert.Equal(effectIdentity, Assert.Single(accepted.Receipts).RecordId);
        }

        await DeliverAuditAsync();
        await FederationLocalExecutionBindingTests.WithPhase6EffectPollingNodeAsync(route, receiverConnection, remote, pin, receiverSecret,
            async (requestSync, verifyPluginStatus) =>
            {
                async Task WaitForAcceptedAsync(long generation)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    deadline.CancelAfter(TimeSpan.FromMinutes(1));
                    await using var control = FederationHubControlDbContext.Open(controlProvider);
                    var project = route.ProjectId.ToString("D");
                    var membership = await control.Set<FederationHubMembership>().AsNoTracking().SingleAsync(
                        row => row.ProjectId == project && row.NodeId == route.NodeId &&
                            row.OwnerSubjectId == route.OwnerSubjectId, deadline.Token);
                    FederationSyncSubscription? work = null;
                    try
                    {
                        do
                        {
                            work = await control.Set<FederationSyncSubscription>().AsNoTracking().SingleAsync(
                                row => row.MembershipKey == membership.Key && row.Branch == route.Branch &&
                                    row.HubEpoch == hubEpoch, deadline.Token);
                            if (work.NodeReportedGeneration >= generation && work.Outcome == "accepted")
                                break;

                            await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
                        } while (true);
                    }
                    catch (OperationCanceledException exception) when (deadline.IsCancellationRequested &&
                        !cancellationToken.IsCancellationRequested)
                    {
                        throw new TimeoutException(
                            $"Receiver did not confirm generation {generation} at head {acceptedHead}. " +
                            $"Last receipt had generation {work?.NodeReportedGeneration}, outcome {work?.Outcome}, " +
                            $"and accepted head {work?.NodeAcceptedHead}.", exception);
                    }

                    Assert.NotNull(work);
                    Assert.Equal(generation, work.NodeReportedGeneration);
                    Assert.Equal("accepted", work.Outcome);
                    Assert.Equal(acceptedHead, work.NodeAcceptedHead);
                    Assert.Equal(acceptedHead, await ReadHeadAsync(receiverConnection, route.Branch, deadline.Token));
                }

                async Task ObserveEffectAsync(int completedRetries, int expectedRetries)
                {
                    var done = await RunPublicationFixtureSqlAsync(receiverConnection,
                        "SELECT Done FROM TodoItems WHERE Id='T1'", cancellationToken);
                    Assert.True(Convert.ToBoolean(done, CultureInfo.InvariantCulture));
                    var result = await RunPublicationFixtureSqlAsync(receiverConnection,
                        "SELECT DoneSummary FROM TodoItems WHERE Id='T1'", cancellationToken);
                    Assert.Equal(Input.Result, Assert.IsType<string>(result));
                    var id = await RunPublicationFixtureSqlAsync(receiverConnection,
                        "SELECT `Reference` FROM TodoItems WHERE Id='T1'", cancellationToken);
                    Assert.Equal(Input.EffectId, Assert.IsType<string>(id));

                    var receipts = await ledger.ReadAsync(route.ProjectId, senderNode, cancellationToken);
                    Assert.Equal(effectRecord, Assert.Single(receipts));
                    var effects = receipts.Select(receipt =>
                    {
                        using var body = JsonDocument.Parse(receipt.Payload);
                        var payload = body.RootElement;
                        Assert.Equal(acceptedHead, payload.GetProperty("commit").GetString());
                        Assert.Equal(receipt.EntityId, payload.GetProperty("effect").GetString());
                        return new EffectRecord(Input.Head, receipt.EntityId,
                            Assert.IsType<string>(payload.GetProperty("result").GetString()));
                    }).ToArray();
                    VerifyHistoryReadback(Input.Head, effects, completedRetries, expectedRetries);
                }

                await WaitForAcceptedAsync(pending.DesiredGeneration);
                await ObserveEffectAsync(completedRetries: 0, expectedRetries: 0);
                await verifyPluginStatus(acceptedHead);
                var generation = pending.DesiredGeneration;
                var completedRetries = 0;
                var receipts = new HashSet<Guid>();
                for (var attempt = 0; attempt < SyncRetries; attempt++)
                {
                    var receipt = await requestSync(Guid.NewGuid());
                    Assert.True(receipt.Generation > generation);
                    generation = receipt.Generation;
                    Assert.NotEqual(Guid.Empty, receipt.ReceiptId);
                    Assert.True(receipts.Add(receipt.ReceiptId));
                    await WaitForAcceptedAsync(generation);
                    await DeliverAuditAsync();
                    completedRetries++;
                }

                await ObserveEffectAsync(completedRetries, SyncRetries);
                await verifyPluginStatus(acceptedHead);
            });
    }
}