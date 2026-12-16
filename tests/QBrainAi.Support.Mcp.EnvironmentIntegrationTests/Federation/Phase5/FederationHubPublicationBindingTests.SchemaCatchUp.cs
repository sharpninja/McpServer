using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

public sealed partial class FederationHubIdentityBindingTests
{
    /// <summary>Seeds exact native S1 without moving the peer, then checks separate main and unpublished feature histories.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and ac-FeatureBranchSchemaCatchUp,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. All native stores and the host process are disposable fixtures.</remarks>
    private static async Task VerifyAuthorizedSchemaCatchUpAsync(FederationProjectRoute route, string peer, string hub,
        FederationNativeCloneRemote source, string pin, string secret, string baseline, string release, string migration,
        Guid epoch, string directory, CancellationToken cancellationToken)
    {
        var temp = Directory.CreateDirectory(Path.Combine(directory, "schema-prefetch"));
        await using (var publisher = new MySqlConnection(hub))
        await using (var owner = new MySqlConnection(peer))
        {
            await publisher.OpenAsync(cancellationToken);
            await owner.OpenAsync(cancellationToken);
            await using var transfer = new FederationDetachedRefTransfer(publisher, temp, ownsSnapshot: false);
            await transfer.PushAsync(publisher, "main", cancellationToken);
            await using var receiver = new FederationDetachedRefTransfer(owner, temp, ownsSnapshot: false);
            await receiver.FetchAsync("main", release, cancellationToken);
            // The host starts with the designated object already fetched, as required by binary preflight.
            await FederationDetachedRefTransfer.ScalarAsync(owner, "CALL DOLT_BRANCH('maintenance/schema-2', @release)",
                cancellationToken, ("@release", release));
        }

        Assert.Equal(baseline, await ReadHeadAsync(peer, "main", cancellationToken));
        const string featureBranch = "feature/unpublished";
        await RunPublicationFixtureSqlAsync(peer, "CALL DOLT_BRANCH('feature/unpublished')", cancellationToken);
        var feature = new MySqlConnectionStringBuilder(peer) { Pooling = false };
        feature.Database += "/" + featureBranch;
        await RunPublicationFixtureSqlAsync(peer, "UPDATE TodoItems SET Title='unpublished B1' WHERE Id='T1'", cancellationToken);
        await RunPublicationFixtureSqlAsync(peer, "CALL DOLT_COMMIT('-Am', 'B1')", cancellationToken);
        var localMain = await ReadHeadAsync(peer, "main", cancellationToken);
        await RunPublicationFixtureSqlAsync(feature.ConnectionString,
            "UPDATE TodoItems SET Title='unpublished F1' WHERE Id='T1'", cancellationToken);
        await RunPublicationFixtureSqlAsync(feature.ConnectionString, "CALL DOLT_COMMIT('-Am', 'F1')", cancellationToken);
        var localFeature = await ReadHeadAsync(peer, featureBranch, cancellationToken);
        Assert.NotEqual(localMain, localFeature);

        async Task VerifyMergedAsync(string connection, string branch, string original, string preserved, CancellationToken token)
        {
            var head = await ReadHeadAsync(peer, branch, token);
            Assert.NotEqual(original, head);
            Assert.NotEqual(release, head);
            foreach (var ancestor in new[] { original, release })
                Assert.Equal(ancestor, await RunPublicationFixtureSqlAsync(connection,
                    "SELECT DOLT_MERGE_BASE(DOLT_HASHOF('HEAD'), @url)", token, ancestor));

            Assert.Equal(preserved,
                await RunPublicationFixtureSqlAsync(connection, "SELECT Title FROM TodoItems WHERE Id='T1'", token));
            Assert.Equal(0, Convert.ToInt32(await RunPublicationFixtureSqlAsync(connection,
                "SELECT ReceiverValue FROM TodoItems WHERE Id='T1'", token), System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(migration, await RunPublicationFixtureSqlAsync(connection,
                "SELECT MAX(MigrationId) FROM __EFMigrationsHistory", token));
        }

        await FederationLocalExecutionBindingTests.VerifyPhase6OperatorSchemaCatchUpAsync(route, peer, source, pin, secret,
            release, epoch, async token =>
            {
                Assert.Equal(localMain, await ReadHeadAsync(peer, "main", token));
                Assert.Equal(localFeature, await ReadHeadAsync(peer, featureBranch, token));
                return;
            }, async token => await ReadHeadAsync(peer, "main", token) != localMain &&
                await ReadHeadAsync(peer, featureBranch, token) != localFeature);

        await VerifyMergedAsync(peer, "main", localMain, "unpublished B1", cancellationToken);
        await VerifyMergedAsync(feature.ConnectionString, featureBranch, localFeature, "unpublished F1", cancellationToken);
    }
}