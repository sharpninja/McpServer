namespace QBrainAi.Support.Mcp.Tests.Federation.Phase4;

/// <summary>Defines shared Phase 4 assertions for mock and native provider bindings.</summary>
/// <remarks>2026-12-08: The linked assertions stay independent of the mock-only test roster.</remarks>
internal static class FederationBranchContract
{
    /// <summary>Runs a branch operation and independently observes its resulting refs and session context.</summary>
    internal static async Task AssertScenarioAsync(string scenario, IFederationBranchProbe probe)
    {
        await probe.CreateFeatureAsync();
        await probe.SelectFeatureAsync("session-a");
        Assert.Equal("feature/search", await probe.ReadSelectionAsync("session-a"));
        Assert.Equal("main", await probe.ReadSelectionAsync("session-b"));

        switch (scenario)
        {
            case "publish":
                await probe.PublishFeatureAsync("F1");
                var published = await probe.ReadAsync();
                Assert.Equal("C0", published.Main);
                Assert.Equal("C0", published.PublishedMain);
                Assert.Equal("F1", published.Feature);
                Assert.Equal("F1", published.PublishedFeature);
                break;
            case "merge":
                var preview = await probe.PreviewMergeAsync();
                Assert.Equal(new BranchMergeHeads("C0", "F1"), preview);
                await probe.AdvanceFeatureAsync();
                Assert.Equal(new BranchMergeReply(409, "head_changed"), await probe.MergeAsync(preview));
                var current = await probe.ReadAsync();
                Assert.Equal("C0", current.Main);
                Assert.Equal("C0", current.PublishedMain);
                Assert.Equal("F2", current.Feature);
                Assert.Equal(0, current.MergeCommits);
                break;
            case "stale":
                var observedAt = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
                var cutoff = new DateTimeOffset(2026, 12, 7, 12, 1, 0, TimeSpan.Zero);
                await probe.ExpireObservationAsync(observedAt);
                var observation = await probe.GetFeatureStatusAsync(cutoff);
                Assert.True(observation.Stale);
                Assert.Equal(observedAt, observation.ObservedAt);
                var retained = await probe.ReadAsync();
                Assert.Equal("F1", retained.Feature);
                Assert.Equal("offline feature draft", retained.Draft);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }
    }

    /// <summary>Represents independent branch operations for mock and provider bindings.</summary>
    internal interface IFederationBranchProbe
    {
        /// <summary>Creates the feature branch and its committed test history.</summary>
        Task CreateFeatureAsync();
        /// <summary>Selects the feature branch in only the named session.</summary>
        Task SelectFeatureAsync(string sessionId);
        /// <summary>Reads the named session's selected context.</summary>
        Task<string> ReadSelectionAsync(string sessionId);
        /// <summary>Publishes an exact feature head through the test publication boundary.</summary>
        Task PublishFeatureAsync(string expectedHead);
        /// <summary>Previews the source and target heads.</summary>
        Task<BranchMergeHeads> PreviewMergeAsync();
        /// <summary>Advances the feature ref after the preview.</summary>
        Task AdvanceFeatureAsync();
        /// <summary>Submits the previously observed heads.</summary>
        Task<BranchMergeReply> MergeAsync(BranchMergeHeads heads);
        /// <summary>Sets the older observation and a feature draft in the test fixture.</summary>
        Task ExpireObservationAsync(DateTimeOffset observedAt);
        /// <summary>Reads the freshness result at the supplied time.</summary>
        Task<BranchObservation> GetFeatureStatusAsync(DateTimeOffset now);
        /// <summary>Reads actual refs, draft and merge history.</summary>
        Task<BranchContractState> ReadAsync();
    }

    /// <summary>The heads bound to a merge preview.</summary>
    internal sealed record BranchMergeHeads(string Main, string Feature);

    /// <summary>The result of an expected-head merge.</summary>
    internal sealed record BranchMergeReply(int Status, string Code);

    /// <summary>The freshness indicators carried with the observed head.</summary>
    internal sealed record BranchObservation(bool Stale, DateTimeOffset ObservedAt);

    /// <summary>Independent local and public branch observations.</summary>
    internal sealed record BranchContractState(
        string Main, string PublishedMain, string? Feature, string? PublishedFeature, string? Draft, int MergeCommits);
}
