using Xunit;

namespace NukeBuild.Tests;

/// <summary>Shared Dolt image lifecycle assertions for unit mocks and Linux integration observations.</summary>
/// <remarks>2026-12-21, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
internal static class DoltRuntimeCacheContract
{
    /// <summary>Counts and identities observed while provisioning and retiring disposable images.</summary>
    public sealed record Observation(
        int PublishedCacheImages,
        bool StableResolvePath,
        bool CacheBytesPreserved,
        bool NoPartialPublication,
        bool ConcurrentStartsSucceeded,
        bool DistinctLiveImages,
        bool CloneUsesSharedExtentsWhenSupported,
        bool WrongPinRefused,
        bool LinkedImageRefused,
        bool FailedLaunchImageRetired,
        bool InterruptedLaunchImageRetired,
        bool StoppedImageRetired,
        bool OtherLiveImagePreserved,
        bool DataAndReceiptsPreserved,
        bool FallbackImageVerifiedAndRetired);

    internal static readonly Observation Expected = new(
        PublishedCacheImages: 1, StableResolvePath: true, CacheBytesPreserved: true, NoPartialPublication: true,
        ConcurrentStartsSucceeded: true, DistinctLiveImages: true, CloneUsesSharedExtentsWhenSupported: true,
        WrongPinRefused: true, LinkedImageRefused: true, FailedLaunchImageRetired: true,
        InterruptedLaunchImageRetired: true, StoppedImageRetired: true, OtherLiveImagePreserved: true,
        DataAndReceiptsPreserved: true, FallbackImageVerifiedAndRetired: true);


    /// <summary>Verifies original-image ownership and a complete native executable fallback lifetime.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    internal static void AssertImageOwnership(ImageOwnership actual)
    {
        Assert.True(actual.SymbolicLinkRefused, nameof(ImageOwnership.SymbolicLinkRefused));
        Assert.True(actual.HardLinkRefused, nameof(ImageOwnership.HardLinkRefused));
        Assert.Equal(2, actual.CloneImages.Length);
        Assert.Equal(2, actual.CloneImages.Select(image => image.Path).Distinct(StringComparer.Ordinal).Count());
        Assert.All(actual.CloneImages, image =>
        {
            Assert.False(string.IsNullOrWhiteSpace(image.Path));
            Assert.True(image.IndependentFile && image.SharedExtentsWithPin, image.Path);
        });
        Assert.True(actual.Fallback.VerifiedPrivateCopy);
        Assert.True(actual.Fallback.Ready);
        Assert.True(actual.Fallback.ProcessExitedBeforeRetirement);
        Assert.True(actual.Fallback.ExecutableRetired);
        Assert.True(actual.Fallback.DataAndReceiptsPreserved);
    }


    /// <summary>Reads machine evidence with complete typed clone and fallback records.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    internal static ImageOwnership ReadImageOwnership(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return Assert.IsType<ImageOwnership>(
            System.Text.Json.JsonSerializer.Deserialize<ImageOwnership>(document.RootElement.GetProperty("ImageOwnership")));
    }
    /// <summary>Records the verified physical properties of a named owned clone.</summary>
    internal sealed record CloneImage(string Path, bool IndependentFile, bool SharedExtentsWithPin);

    /// <summary>Records a real child process lifetime on the fallback filesystem.</summary>
    internal sealed record FallbackLifetime(bool VerifiedPrivateCopy, bool Ready, bool ProcessExitedBeforeRetirement,
        bool ExecutableRetired, bool DataAndReceiptsPreserved);

    /// <summary>Separates source alias refusal, named reflink evidence and the native fallback lifetime.</summary>
    internal sealed record ImageOwnership(bool SymbolicLinkRefused, bool HardLinkRefused,
        CloneImage[] CloneImages, FallbackLifetime Fallback);
    /// <summary>Records public Windows resolver results and refusal-side effects for one runtime path.</summary>
    /// <remarks>2026-12-23: TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    internal sealed record WindowsRuntimePathObservation(
        bool ResolvedOwnedExecutable, bool RefusedBeforeRuntimeAccess, bool ParentCachePreserved,
        bool SiblingPreserved, bool DataPreserved, bool ReceiptsPreserved);

    /// <summary>Requires the expected public resolution result and preservation of independent artifacts.</summary>
    /// <param name="linkedDirectory">Whether the supplied path includes a linked runtime directory.</param>
    /// <param name="observation">The independently observed resolution and artifact state.</param>
    /// <remarks>2026-12-23: TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    internal static void AssertWindowsRuntimePath(bool linkedDirectory, WindowsRuntimePathObservation observation)
    {
        Assert.Equal(!linkedDirectory, observation.ResolvedOwnedExecutable);
        Assert.Equal(linkedDirectory, observation.RefusedBeforeRuntimeAccess);
        Assert.True(observation.ParentCachePreserved);
        Assert.True(observation.SiblingPreserved);
        Assert.True(observation.DataPreserved);
        Assert.True(observation.ReceiptsPreserved);
    }


    /// <summary>Reports one independently retired Windows runtime and its underlying filesystem behavior.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    internal sealed record WindowsRuntimeImage(string Root, string Path, bool SameVerifiedBytes, bool IndependentFile,
        bool CloneCapable, bool SharedExtents, FallbackLifetime Lifetime, bool ParentAndSiblingPreserved);

    /// <summary>Requires physical observations for all Windows roots and rejects same-content aliases.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    internal static void AssertWindowsImageOwnership(bool symbolicLinkRefused, bool hardLinkRefused,
        IReadOnlyList<WindowsRuntimeImage> images)
    {
        Assert.True(symbolicLinkRefused);
        Assert.True(hardLinkRefused);
        Assert.Equal(["Atlas", "lifecycle-a", "lifecycle-b"], images.Select(image => image.Root).Order(StringComparer.Ordinal));
        Assert.Equal(images.Count, images.Select(image => image.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(images, image =>
        {
            Assert.False(string.IsNullOrWhiteSpace(image.Path));
            Assert.True(image.SameVerifiedBytes && image.IndependentFile, image.Root);
            Assert.Equal(image.CloneCapable, image.SharedExtents);
            Assert.True(image.Lifetime.VerifiedPrivateCopy && image.Lifetime.Ready, image.Root);
            Assert.True(image.Lifetime.ProcessExitedBeforeRetirement && image.Lifetime.ExecutableRetired, image.Root);
            Assert.True(image.Lifetime.DataAndReceiptsPreserved && image.ParentAndSiblingPreserved, image.Root);
        });
    }

    /// <summary>Checks file identity and complete source and target extent observations captured before retirement.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    internal static void AssertWindowsFileStorage(WindowsFileStorage source, WindowsFileStorage target)
    {
        Assert.StartsWith("0x", source.FileId, StringComparison.Ordinal);
        Assert.StartsWith("0x", target.FileId, StringComparison.Ordinal);
        if (source.Volume == target.Volume)
        {
            Assert.NotEqual(source.FileId, target.FileId);
            Assert.Equal(source.CanClone, target.CanClone);
            if (target.CanClone)
            {
                Assert.NotEmpty(source.Extents);
                Assert.Equal(source.Extents, target.Extents);
            }
        }
    }

    /// <summary>Kernel-derived volume capability, independent file identifier and physical extent tuples of a pinned image.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    internal sealed record WindowsFileStorage(uint Volume, bool CanClone, string FileId, string[] Extents);

    /// <summary>Checks independently observed production or mock behavior against the acceptance criterion.</summary>
    internal static void AssertContract(Observation actual)
    {
        Assert.True(actual.PublishedCacheImages == Expected.PublishedCacheImages, nameof(Observation.PublishedCacheImages));
        Assert.True(actual.StableResolvePath, nameof(Observation.StableResolvePath));
        Assert.True(actual.CacheBytesPreserved, nameof(Observation.CacheBytesPreserved));
        Assert.True(actual.NoPartialPublication, nameof(Observation.NoPartialPublication));
        Assert.True(actual.ConcurrentStartsSucceeded, nameof(Observation.ConcurrentStartsSucceeded));
        Assert.True(actual.DistinctLiveImages, nameof(Observation.DistinctLiveImages));
        Assert.True(actual.CloneUsesSharedExtentsWhenSupported, nameof(Observation.CloneUsesSharedExtentsWhenSupported));
        Assert.True(actual.WrongPinRefused, nameof(Observation.WrongPinRefused));
        Assert.True(actual.LinkedImageRefused, nameof(Observation.LinkedImageRefused));
        Assert.True(actual.FailedLaunchImageRetired, nameof(Observation.FailedLaunchImageRetired));
        Assert.True(actual.InterruptedLaunchImageRetired, nameof(Observation.InterruptedLaunchImageRetired));
        Assert.True(actual.StoppedImageRetired, nameof(Observation.StoppedImageRetired));
        Assert.True(actual.OtherLiveImagePreserved, nameof(Observation.OtherLiveImagePreserved));
        Assert.True(actual.DataAndReceiptsPreserved, nameof(Observation.DataAndReceiptsPreserved));
        Assert.True(actual.FallbackImageVerifiedAndRetired, nameof(Observation.FallbackImageVerifiedAndRetired));
    }
}