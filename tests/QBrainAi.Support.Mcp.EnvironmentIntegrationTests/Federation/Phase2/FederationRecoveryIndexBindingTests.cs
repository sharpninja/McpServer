using System.Net.Http.Json;
using QBrainAi.Client.Models;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationRecoveryIndexContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Proves the normal TODO keyword query observes an incoming native commit without using an older index entry.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-004, FR-MCP-184 ac-AcceptedHeadRebuildsBranchIndex,
    /// TR-MCP-FEDERATION-011 and TEST-MCP-232. Prime the original query, deliver a peer commit and
    /// check the same running app before and after its derived read model refreshes.</remarks>
    [Fact]
    public async Task AcceptedHeadRebuildsBranchIndex()
    {
        await using var node = new NativeLocalExecutionProbe("LG", "LocalProxy");
        await node.PrepareAsync();
        var previousHead = node.ReadIndexFixtureHead();
        Assert.Equal("old", await node.QueryIndexedTitleAsync("old"));
        Assert.Null(await node.QueryIndexedTitleAsync("peer"));

        var acceptedHead = node.ImportIndexFixtureCommit(previousHead);
        Assert.NotEqual(previousHead, acceptedHead);
        var expected = new IndexInput(previousHead, acceptedHead, "old", "peer commit");

        var reads = await Task.WhenAll(node.QueryIndexedTitleAsync("peer"), node.QueryIndexedTitleAsync("peer"));
        Assert.Null(await node.QueryIndexedTitleAsync("old"));
        var rebuiltValue = await node.QueryIndexedTitleAsync("peer");
        var rebuiltHead = node.ReadIndexFixtureHead();
        Verify(expected, new IndexObservation(acceptedHead, rebuiltHead,
            reads.Select(value => new IndexedRead(acceptedHead, value)).ToArray(),
            new IndexedRead(rebuiltHead, rebuiltValue)));

        await node.RestartAsync("LG");
        Assert.Equal(acceptedHead, node.ReadIndexFixtureHead());
        Assert.Null(await node.QueryIndexedTitleAsync("old"));
        Assert.Equal(expected.AcceptedValue, await node.QueryIndexedTitleAsync("peer"));

        node.SeedBranchDraft();
        Assert.Equal(acceptedHead, node.ReadIndexFixtureHead());
        Assert.Equal("agent1 draft", await node.QueryIndexedTitleAsync("draft"));
        Assert.Null(await node.QueryIndexedTitleAsync("peer"));
    }

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Reads the native branch head independently of the derived query.</summary>
        internal string ReadIndexFixtureHead() =>
            Assert.IsType<string>(Assert.IsType<LocalProjectDoltFixture>(_dolt).ReadNativeBranch(Route.Branch));

        /// <summary>Accepts a real commit from the fixture's independently seeded peer.</summary>
        internal string ImportIndexFixtureCommit(string previousHead) =>
            Assert.IsType<LocalProjectDoltFixture>(_dolt).ImportRecoveryPeerCommit(previousHead, Route.ProjectId);

        /// <summary>Queries the same project and item through the normal authenticated TODO endpoint.</summary>
        internal async Task<string?> QueryIndexedTitleAsync(string keyword)
        {
            using var request = CreateRequest(HttpMethod.Get, string.Empty);
            request.RequestUri = new Uri($"/qbrainai/todo?id={FederationLocalExecutionContract.TodoId}" +
                $"&keyword={Uri.EscapeDataString(keyword)}", UriKind.Relative);
            using var response = await Client.SendAsync(request, TestContext.Current.CancellationToken);
            response.EnsureSuccessStatusCode();
            var result = Assert.IsType<TodoQueryResult>(
                await response.Content.ReadFromJsonAsync<TodoQueryResult>(TestContext.Current.CancellationToken));
            Assert.InRange(result.TotalCount, 0, 1);
            return result.Items.SingleOrDefault()?.Title;
        }
    }
}
