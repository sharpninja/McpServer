using System.Text.Json;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase6;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Verifies the simultaneous U06 outage against three independent native Atlas peers.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174/175/178/179/181/185, TEST-MCP-222/223/226/227/229
/// and TEST-MCP-233 ac-Phase8PinnedGatewayReconnects.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8PartitionTests(ITestOutputHelper output)
{
    /// <summary>Requires local work during the partition and automatic publication in the approved recovery order.</summary>
    [Fact]
    public async Task BothPeersCommitOfflineAndRecoverInOrder()
    {
        var proof = await Phase8ThreePeerFixture.RunAsync(async peers =>
        {
            var ports = peers.ToDictionary(peer => peer.Name[^1], peer => checked((uint)peer.Port));
            var observed = await FederationIncomingOwnerApplyTests.ObserveSinglePublisherAsync(
                ports, author: 'H', retainHubDraft: false, partition: true);
            return Assert.IsType<FederationIncomingOwnerApplyTests.Phase8PartitionEvidence>(observed.Partition);
        }, output);

        Assert.Equal(new long[] { 1, 2, 3 },
            new[] { proof.HubPublication.PublishedGeneration, proof.FirstMerge.PublishedGeneration, proof.SecondMerge.PublishedGeneration });
        Assert.Equal((proof.SecondMerge.PublishedHead, 3L, "accepted"),
            (proof.PeerAReceive.Head, proof.PeerAReceive.Generation, proof.PeerAReceive.Outcome));
        Assert.Equal((proof.SecondMerge.PublishedHead, 3L, "accepted"),
            (proof.HubReceive.Head, proof.HubReceive.Generation, proof.HubReceive.Outcome));
        output.WriteLine(JsonSerializer.Serialize(proof));
    }
}
