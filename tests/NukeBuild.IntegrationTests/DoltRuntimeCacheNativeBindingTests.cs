using System.Diagnostics;
using System.Text.Json;
using NukeBuild.Tests;

namespace NukeBuild.IntegrationTests;

/// <summary>Binds the mock-proven image lifecycle assertions to the native Linux integration runner.</summary>
/// <remarks>
/// 2026-12-21: TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
/// 2026-12-22: Require separate alias refusals, named clone evidence and a native non-reflink lifetime.
/// </remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Linux")]
public sealed class DoltRuntimeCacheNativeBindingTests
{
    /// <summary>Observes pinned executable bytes, native process ownership, and exact image retirement.</summary>
    [Fact]
    public async Task UsesOneVerifiedCacheAndRetiresOwnedExecutableImages()
    {
        var root = DoltTestInstanceNativeBindingTests.FindRepositoryRoot();
        var script = Path.Combine(root, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltRuntimeCache.ps1");
        var evidence = Path.Combine(root, "TestResults", "dolt-runtime-cache-" + Guid.NewGuid().ToString("N"));
        var start = new ProcessStartInfo("pwsh") { WorkingDirectory = root };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-File", script, "-RepositoryRoot", root, "-EvidenceRoot", evidence })
            start.ArgumentList.Add(arg);

        const string archiveName = "dolt-linux-amd64.tar.gz";
        var cachedArchive = Path.Combine(root, "TestResults", "dolt-test-instances", "runtime", archiveName);
        if (File.Exists(cachedArchive))
        {
            start.ArgumentList.Add("-ArchiveSource");
            start.ArgumentList.Add(cachedArchive);
        }

        var result = await BoundedProcess.RunAsync(start, TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, $"Dolt cache evidence {evidence}. {result.Stdout}{result.Stderr}");
        var observed = JsonSerializer.Deserialize<DoltRuntimeCacheContract.Observation>(result.Stdout);
        Assert.NotNull(observed);
        DoltRuntimeCacheContract.AssertContract(observed);
        DoltRuntimeCacheContract.AssertImageOwnership(DoltRuntimeCacheContract.ReadImageOwnership(result.Stdout));
        TestContext.Current.TestOutputHelper?.WriteLine(result.Stdout);
    }
}
