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


    /// <summary>Proves that either kind of linked cache entry invalidates the observation independently.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ResolveDoltRuntimeRejectsSymbolicAndHardLinkedCacheEntries(bool symbolicLinkRefused, bool hardLinkRefused)
    {
        var actual = Ownership() with { SymbolicLinkRefused = symbolicLinkRefused, HardLinkRefused = hardLinkRefused };
        if (symbolicLinkRefused && hardLinkRefused)
            AssertImageOwnership(actual);
        else
            Assert.ThrowsAny<XunitException>(() => AssertImageOwnership(actual));
    }

    /// <summary>Proves each named reflink and each independent event in the fallback lifetime must be observed.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    [Theory]
    [InlineData("complete")]
    [InlineData("first-clone-unshared")]
    [InlineData("second-clone-unshared")]
    [InlineData("second-clone-alias")]
    [InlineData("duplicate-path")]
    [InlineData("fallback-unverified")]
    [InlineData("fallback-not-started")]
    [InlineData("fallback-retired-before-exit")]
    [InlineData("fallback-executable-left")]
    [InlineData("fallback-data-lost")]
    public void OwnedDoltStartStopOnNonReflinkFilesystemAndPerImageExtents(string state)
    {
        var actual = Ownership();
        actual = state switch
        {
            "complete" => actual,
            "first-clone-unshared" => actual with { CloneImages = [actual.CloneImages[0] with { SharedExtentsWithPin = false }, actual.CloneImages[1]] },
            "second-clone-unshared" => actual with { CloneImages = [actual.CloneImages[0], actual.CloneImages[1] with { SharedExtentsWithPin = false }] },
            "second-clone-alias" => actual with { CloneImages = [actual.CloneImages[0], actual.CloneImages[1] with { IndependentFile = false }] },
            "duplicate-path" => actual with { CloneImages = [actual.CloneImages[0], actual.CloneImages[0]] },
            "fallback-unverified" => actual with { Fallback = actual.Fallback with { VerifiedPrivateCopy = false } },
            "fallback-not-started" => actual with { Fallback = actual.Fallback with { Ready = false } },
            "fallback-retired-before-exit" => actual with { Fallback = actual.Fallback with { ProcessExitedBeforeRetirement = false } },
            "fallback-executable-left" => actual with { Fallback = actual.Fallback with { ExecutableRetired = false } },
            "fallback-data-lost" => actual with { Fallback = actual.Fallback with { DataAndReceiptsPreserved = false } },
            _ => throw new ArgumentOutOfRangeException(nameof(state)),
        };

        if (state == "complete")
            AssertImageOwnership(actual);
        else
            Assert.ThrowsAny<XunitException>(() => AssertImageOwnership(actual));
    }


    /// <summary>Rejects truncated clone rows while accepting independently authored nested evidence.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OwnedDoltEvidenceRequiresStructuredCloneAndFallbackRecords(bool fullyStructured)
    {
        const string structured = """
            {"ImageOwnership":{"SymbolicLinkRefused":true,"HardLinkRefused":true,"CloneImages":[
            {"Path":"node-a/dolt","IndependentFile":true,"SharedExtentsWithPin":true},
            {"Path":"node-b/dolt","IndependentFile":true,"SharedExtentsWithPin":true}],
            "Fallback":{"VerifiedPrivateCopy":true,"Ready":true,"ProcessExitedBeforeRetirement":true,
            "ExecutableRetired":true,"DataAndReceiptsPreserved":true}}}
            """;
        const string truncated = """
            {"ImageOwnership":{"SymbolicLinkRefused":true,"HardLinkRefused":true,
            "CloneImages":["System.Collections.Specialized.OrderedDictionary","System.Collections.Specialized.OrderedDictionary"],
            "Fallback":{"VerifiedPrivateCopy":true,"Ready":true,"ProcessExitedBeforeRetirement":true,
            "ExecutableRetired":true,"DataAndReceiptsPreserved":true}}}
            """;
        if (fullyStructured)
            AssertImageOwnership(ReadImageOwnership(structured));
        else
            Assert.Throws<JsonException>(() => ReadImageOwnership(truncated));
    }
    /// <summary>Accepts Windows ownership proof only with independent observations for each exact fixture root.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    [Theory]
    [InlineData("clone")]
    [InlineData("fallback")]
    [InlineData("hard-link")]
    [InlineData("symbolic-link")]
    [InlineData("same-file")]
    [InlineData("wrong-bytes")]
    [InlineData("atlas-extents")]
    [InlineData("first-root-extents")]
    [InlineData("second-root-extents")]
    [InlineData("wrong-fallback-capability")]
    [InlineData("missing-root")]
    [InlineData("same-path")]
    [InlineData("retired-before-exit")]
    [InlineData("fallback-no-readiness")]
    [InlineData("sibling-removed")]
    [InlineData("receipts-removed")]
    public void WindowsOwnedRootsVerifySharedExtentsAndRejectRuntimeAliases(string outcome)
    {
        var cloneCapable = outcome is not ("fallback" or "wrong-fallback-capability" or "fallback-no-readiness");
        var lifetime = new FallbackLifetime(true, true, true, true, true);
        WindowsRuntimeImage[] images =
        [
            new("Atlas", "F:/test/Atlas/dolt.exe", true, true, cloneCapable, cloneCapable, lifetime, true),
            new("lifecycle-a", "F:/test/lifecycle-a/dolt.exe", true, true, cloneCapable, cloneCapable, lifetime, true),
            new("lifecycle-b", "F:/test/lifecycle-b/dolt.exe", true, true, cloneCapable, cloneCapable, lifetime, true),
        ];

        images = outcome switch
        {
            "same-file" => [images[0] with { IndependentFile = false }, images[1], images[2]],
            "wrong-bytes" => [images[0], images[1] with { SameVerifiedBytes = false }, images[2]],
            "atlas-extents" => [images[0] with { SharedExtents = false }, images[1], images[2]],
            "first-root-extents" => [images[0], images[1] with { SharedExtents = false }, images[2]],
            "second-root-extents" => [images[0], images[1], images[2] with { SharedExtents = false }],
            "wrong-fallback-capability" => [images[0], images[1], images[2] with { SharedExtents = true }],
            "missing-root" => [images[0], images[1]],
            "same-path" => [images[0], images[1], images[2] with { Path = images[0].Path }],
            "retired-before-exit" => [images[0], images[1] with { Lifetime = lifetime with { ProcessExitedBeforeRetirement = false } }, images[2]],
            "fallback-no-readiness" => [images[0], images[1], images[2] with { Lifetime = lifetime with { Ready = false } }],
            "sibling-removed" => [images[0], images[1], images[2] with { ParentAndSiblingPreserved = false }],
            "receipts-removed" => [images[0] with { Lifetime = lifetime with { DataAndReceiptsPreserved = false } }, images[1], images[2]],
            _ => images,
        };

        void Verify() => AssertWindowsImageOwnership(outcome != "symbolic-link", outcome != "hard-link", images);
        if (outcome is "clone" or "fallback")
            Verify();
        else
            Assert.ThrowsAny<XunitException>(Verify);
    }

    /// <summary>Checks ordinary runtime resolution and independent refusal at both Windows path boundaries.</summary>
    /// <param name="linkedDirectory">Whether the archive directory or its nested binary directory is linked.</param>
    /// <param name="defect">An incorrect observable supplied by the mock, or an empty string for a valid result.</param>
    /// <remarks>2026-12-23: TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    [Theory]
    [InlineData(null, "")]
    [InlineData("dolt-windows-amd64", "")]
    [InlineData("dolt-windows-amd64/bin", "")]
    [InlineData(null, nameof(WindowsRuntimePathObservation.ResolvedOwnedExecutable))]
    [InlineData("dolt-windows-amd64/bin", nameof(WindowsRuntimePathObservation.ResolvedOwnedExecutable))]
    [InlineData("dolt-windows-amd64/bin", nameof(WindowsRuntimePathObservation.RefusedBeforeRuntimeAccess))]
    [InlineData("dolt-windows-amd64/bin", nameof(WindowsRuntimePathObservation.ParentCachePreserved))]
    [InlineData("dolt-windows-amd64/bin", nameof(WindowsRuntimePathObservation.SiblingPreserved))]
    [InlineData("dolt-windows-amd64/bin", nameof(WindowsRuntimePathObservation.DataPreserved))]
    [InlineData("dolt-windows-amd64/bin", nameof(WindowsRuntimePathObservation.ReceiptsPreserved))]
    public void WindowsResolveBinaryRefusesLinkedRuntimeDirectories(string? linkedDirectory, string defect)
    {
        var expected = linkedDirectory is not null
            ? new WindowsRuntimePathObservation(false, true, true, true, true, true)
            : new WindowsRuntimePathObservation(true, false, true, true, true, true);
        var actual = defect switch
        {
            "" => expected,
            nameof(WindowsRuntimePathObservation.ResolvedOwnedExecutable) =>
                expected with { ResolvedOwnedExecutable = !expected.ResolvedOwnedExecutable },
            nameof(WindowsRuntimePathObservation.RefusedBeforeRuntimeAccess) =>
                expected with { RefusedBeforeRuntimeAccess = false },
            nameof(WindowsRuntimePathObservation.ParentCachePreserved) =>
                expected with { ParentCachePreserved = false },
            nameof(WindowsRuntimePathObservation.SiblingPreserved) =>
                expected with { SiblingPreserved = false },
            nameof(WindowsRuntimePathObservation.DataPreserved) =>
                expected with { DataPreserved = false },
            nameof(WindowsRuntimePathObservation.ReceiptsPreserved) =>
                expected with { ReceiptsPreserved = false },
            _ => throw new ArgumentOutOfRangeException(nameof(defect)),
        };

        if (defect.Length == 0)
            AssertWindowsRuntimePath(linkedDirectory is not null, actual);
        else
            Assert.ThrowsAny<XunitException>(() => AssertWindowsRuntimePath(linkedDirectory is not null, actual));
    }


    /// <summary>Provides authored evidence for two independent images and a clean fallback lifetime.</summary>
    private static ImageOwnership Ownership() =>
        new(true, true, [new("node-a/dolt", true, true), new("node-b/dolt", true, true)], new(true, true, true, true, true));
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
