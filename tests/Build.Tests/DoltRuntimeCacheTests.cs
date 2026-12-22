using System.Text.Json;
using Xunit;
using Xunit.Sdk;

namespace NukeBuild.Tests;

using static NukeBuild.Tests.DoltRuntimeCacheContract;

/// <summary>Verifies the observable Linux runner image lifecycle.</summary>
/// <remarks>2026-12-21, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
public sealed class DoltRuntimeCacheTests
{
    /// <summary>Requires the complete lifecycle contract against a scripted valid observation.</summary>
    [Fact]
    public void AcceptsOneExtractionAndScopedImageLifetimes() => AssertContract(Expected);

    /// <summary>Proves that each expected observable is checked independently.</summary>
    [Theory]
    [InlineData(nameof(Observation.PublishedCacheImages))]
    [InlineData(nameof(Observation.StableResolvePath))]
    [InlineData(nameof(Observation.CacheBytesPreserved))]
    [InlineData(nameof(Observation.NoPartialPublication))]
    [InlineData(nameof(Observation.ConcurrentStartsSucceeded))]
    [InlineData(nameof(Observation.DistinctLiveImages))]
    [InlineData(nameof(Observation.CloneUsesSharedExtentsWhenSupported))]
    [InlineData(nameof(Observation.WrongPinRefused))]
    [InlineData(nameof(Observation.LinkedImageRefused))]
    [InlineData(nameof(Observation.FailedLaunchImageRetired))]
    [InlineData(nameof(Observation.InterruptedLaunchImageRetired))]
    [InlineData(nameof(Observation.StoppedImageRetired))]
    [InlineData(nameof(Observation.OtherLiveImagePreserved))]
    [InlineData(nameof(Observation.DataAndReceiptsPreserved))]
    [InlineData(nameof(Observation.FallbackImageVerifiedAndRetired))]
    public void RejectsEachIndependentCacheRegression(string defect)
    {
        var json = JsonSerializer.SerializeToNode(Expected)!.AsObject();
        json[defect] = defect == nameof(Observation.PublishedCacheImages)
            ? System.Text.Json.Nodes.JsonValue.Create(2)
            : System.Text.Json.Nodes.JsonValue.Create(false);
        var invalid = json.Deserialize<Observation>()!;
        var failure = Assert.ThrowsAny<XunitException>(() => AssertContract(invalid));
        Assert.Contains(defect, failure.Message, StringComparison.Ordinal);
    }

}
