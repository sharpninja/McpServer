using System.Diagnostics;
using System.Text.Json;
using NukeBuild.Tests;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Runs a workload while the three Nuke-provisioned Atlas peers are alive.</summary>
/// <remarks>
/// 2026-12-20: TASK-FEDPH8-001, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. Correlate each live process and its cleanup
/// in the same disposable run and retain the unrelated SQLite witness.
/// </remarks>
internal static class Phase8ThreePeerFixture
{
    private const string ReadyPrefix = "FEDERATION_PHASE8_FIXTURE ";
    private static readonly JsonSerializerOptions ReceiptOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Provisions peers, runs the workload, and verifies teardown before returning its observations.</summary>
    /// <param name="workload">The workload that runs against the live, loopback-only peers.</param>
    /// <param name="output">The integration test output receiving the fixture evidence path.</param>
    /// <returns>The observations collected by the workload.</returns>
    internal static async Task<T> RunAsync<T>(Func<Phase0FixturePeer[], Task<T>> workload, ITestOutputHelper output)
    {
        var repository = Environment.GetEnvironmentVariable("MCP_REPOSITORY_ROOT");
        Assert.False(string.IsNullOrWhiteSpace(repository));
        var run = Path.GetFullPath(Path.Combine(repository, "TestResults", "phase8-acceptance-" + Guid.NewGuid().ToString("N")));
        var witness = Path.Combine(run, "unrelated");
        var evidence = Path.Combine(run, "dolt-native-binding-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(witness);
        var expected = DoltFixtureSqliteWitness.Seed(witness);

        var script = Path.Combine(repository, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltTestInstance.ps1");
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh")
        {
            WorkingDirectory = repository,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", repository, "-EvidenceRoot", evidence, "-ThreePeerFixture", "-ThreePeerWorkload" })
            start.ArgumentList.Add(argument);

        output.WriteLine($"Phase 8 native fixture evidence directory {evidence}");
        using var process = Process.Start(start);
        Assert.NotNull(process);
        var stderr = process.StandardError.ReadToEndAsync();
        FixtureReady? manifest = null;
        T observations;
        try
        {
            var cancellation = TestContext.Current.CancellationToken;
            while (await process.StandardOutput.ReadLineAsync(cancellation) is { } line)
            {
                if (line.StartsWith(ReadyPrefix, StringComparison.Ordinal))
                {
                    manifest = JsonSerializer.Deserialize<FixtureReady>(line[ReadyPrefix.Length..], ReceiptOptions);
                    break;
                }
                output.WriteLine(line);
            }

            Assert.NotNull(manifest);
            Assert.Equal(Environment.MachineName, manifest.Host);
            Assert.Equal(new[] { "FED-ATLAS-A", "FED-ATLAS-B", "FED-ATLAS-H" },
                manifest.Peers.Select(peer => peer.Name).Order(StringComparer.Ordinal));
            Assert.Equal(3, manifest.Peers.Select(peer => peer.Port).Distinct().Count());
            Assert.Equal(3, manifest.Peers.Select(peer => peer.ProcessId).Distinct().Count());
            Assert.Equal(3, manifest.Peers.Select(peer => peer.Root).Distinct(StringComparer.Ordinal).Count());
            Assert.All(manifest.Peers, peer =>
            {
                Assert.True(peer.IsRunning);
                Assert.False(peer.ProductionEnrolled);
                Assert.Equal("127.0.0.1", peer.Address);
                Assert.InRange(peer.Port, 1024, 65535);
                Assert.StartsWith(evidence + Path.DirectorySeparatorChar, Path.GetFullPath(peer.Root),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            });
            observations = await workload(manifest.Peers);
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    await process.StandardInput.WriteLineAsync("release");
                    process.StandardInput.Close();
                }
                catch (IOException) when (process.HasExited)
                {
                    // The child exited between the liveness check and the pipe write.
                }
            }
            var stdout = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            output.WriteLine(await stdout);
            output.WriteLine(await stderr);
        }

        Assert.Equal(0, process.ExitCode);
        var path = Path.Combine(evidence, "three-peer-observations.json");
        var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        var receipt = JsonSerializer.Deserialize<FixtureClosed>(bytes, ReceiptOptions);
        Assert.NotNull(receipt);
        Assert.Equal(manifest.Host, receipt.Host);
        Assert.Empty(receipt.Errors);
        Assert.Equal(manifest.Peers, receipt.Running);
        Assert.Equal(manifest.Peers.Select(peer => peer with { IsRunning = false }).OrderBy(peer => peer.Name, StringComparer.Ordinal),
            receipt.Stopped.OrderBy(peer => peer.Name, StringComparer.Ordinal));
        Assert.Equal(4, receipt.Unrelated.Length);
        Assert.All(receipt.Unrelated, snapshot => Assert.Equal(
            expected.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            snapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal)));
        if (OperatingSystem.IsWindows())
            AssertWindowsRuntimeRetired(repository, evidence, receipt.WindowsRuntime);
        return observations;
    }

    /// <summary>Checks the staged parent pins and retirement of the nested runtime while retaining peer evidence.</summary>
    /// <remarks>2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234 ac-DoltTestRuntimeReusesVerifiedImage.</remarks>
    private static void AssertWindowsRuntimeRetired(string repository, string evidence, FixtureRuntime? runtime)
    {
        Assert.NotNull(runtime);
        Assert.True(runtime.Retired);
        Assert.Equal(new[] { "dolt-windows-amd64.zip", "dolt-windows-amd64/bin/dolt.exe" },
            runtime.Files.Keys.Order(StringComparer.Ordinal));
        foreach (var (relative, file) in runtime.Files)
        {
            Assert.Equal(Path.GetFullPath(Path.Combine(repository, "TestResults/dolt-test-instances/runtime", relative)),
                Path.GetFullPath(file.Source), ignoreCase: true);
            Assert.Equal(Path.GetFullPath(Path.Combine(evidence, "atlas/TestResults/dolt-test-instances/runtime", relative)),
                Path.GetFullPath(file.Target), ignoreCase: true);
            Assert.True(File.Exists(file.Source));
            Assert.False(File.Exists(file.Target));
            if (relative.EndsWith(".exe", StringComparison.Ordinal))
                DoltRuntimeCacheContract.AssertWindowsFileStorage(
                    Assert.IsType<DoltRuntimeCacheContract.WindowsFileStorage>(file.SourceStorage),
                    Assert.IsType<DoltRuntimeCacheContract.WindowsFileStorage>(file.TargetStorage));
            using var source = File.OpenRead(file.Source);
            Assert.Equal(file.Sha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(source)));
        }
    }

    /// <summary>Native peer observations delivered over the private pipe before executing the workload.</summary>
    private sealed record FixtureReady(string Host, Phase0FixturePeer[] Peers);

    /// <summary>Native lifecycle observations and SQLite byte fingerprints across the workload.</summary>
    private sealed record FixtureClosed(string Host, Phase0FixturePeer[] Running, Phase0FixturePeer[] Stopped,
        Dictionary<string, string>[] Unrelated, string[] Errors, FixtureRuntime? WindowsRuntime);

    /// <summary>Observed staging and retirement evidence for the pinned Windows runtime.</summary>
    private sealed record FixtureRuntime(Dictionary<string, FixtureRuntimeFile> Files, bool Retired);

    /// <summary>Paths and observed checksum of one private runtime file before fixture startup.</summary>
    private sealed record FixtureRuntimeFile(string Source, string Target, string Sha256,
        DoltRuntimeCacheContract.WindowsFileStorage? SourceStorage, DoltRuntimeCacheContract.WindowsFileStorage? TargetStorage);
}
