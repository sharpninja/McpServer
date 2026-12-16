using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using QBrainAi.Tests.Shared;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Runs live protected publication in the dedicated Phase 1 provider lane.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-FourProvidersResolve; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// Reuse the Phase 0 oracle with fresh native refs, a fresh TLS publisher and a durable readback.</remarks>
public sealed partial class DoltCommitBoundaryTests
{
    /// <summary>Exercises clean, dirty, stale-head, and dropped-reply publication with one pinned native binary.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// Retain scenario receipts in the provider lane while staging native working directories under a shorter
    /// repository-local test path so Windows can start each owned Dolt process.</remarks>
    [Fact]
    public async Task DoltGuardedPublicationDroppedReplyRecoversSameRequestAtCurrentHead()
    {
        var root = TestRepositoryRoot.Resolve();
        var directory = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_PUBLICATION_RESULTS")
            ?? Path.Combine(root, "TestResults", "phase1-guarded-publication");
        var runId = Guid.NewGuid().ToString("N");
        var receipts = Directory.CreateDirectory(Path.Combine(directory, runId)).FullName;
        var runtime = Directory.CreateDirectory(Path.Combine(root, "TestResults", "publication-runtime", runId)).FullName;
        var assembly = Path.Combine(AppContext.BaseDirectory, "QBrainAi.ProcessTree.TestHelper.dll");
        var launcher = Path.Combine(root, "tools", "powershell", "federation", "Invoke-DoltTestInstance.ps1");
        var fixture = Path.Combine(root, "tests", "QBrainAi.Support.Mcp.EnvironmentIntegrationTests",
            "Federation", "Phase1", "Fixtures", "Invoke-GuardedPublicationFixture.ps1");

        var native = await RunPublicationToolAsync(root, "-File", launcher, "-Operation", "ResolveBinary", "-RepositoryRoot", root);
        using var pin = JsonDocument.Parse(native);
        var dolt = pin.RootElement.GetProperty("path").GetString()!;
        var expectedPin = pin.RootElement.GetProperty("sha256").GetString();
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")
            ?? throw new InvalidOperationException("The test host did not identify its .NET executable.");

        foreach (var scenario in new (string Name, string[] Options)[]
        {
            ("clean", []),
            ("dirty", ["-SourceDirty", "-HubDirty"]),
            ("stale", ["-RejectStaleHead"]),
            ("dropped-reply", ["-Fault", "ReplyLost"]),
        })
        {
            var receiptPath = Path.Combine(receipts, scenario.Name + ".json");
            var arguments = new string[]
            {
                "-File", fixture, "-Runtime", runtime, "-Assembly", assembly, "-Dolt", dolt,
                "-Dotnet", dotnet, "-Receipt", receiptPath,
            };
            var summaryText = await RunPublicationToolAsync(root, [.. arguments, .. scenario.Options]);
            using var summary = JsonDocument.Parse(summaryText);
            var observed = summary.RootElement;
            var capture = File.ReadAllText(receiptPath);
            using var receipt = JsonDocument.Parse(capture);
            output.WriteLine("{0}: {1}", scenario.Name, summaryText);
            output.WriteLine(capture);
            Assert.True(observed.GetProperty("passed").GetBoolean(), observed.ToString());
            Assert.True(receipt.RootElement.GetProperty("allOwnedProcessesExited").GetBoolean());
            Assert.Equal(expectedPin, receipt.RootElement.GetProperty("doltSha256").GetString());
            using var receiptStream = File.OpenRead(receiptPath);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(receiptStream)), observed.GetProperty("sha256").GetString());
        }
    }

    /// <summary>Runs a repository-owned PowerShell tool with redirected handles and bounded fixture teardown.</summary>
    private static async Task<string> RunPublicationToolAsync(string root, params string[] arguments)
    {
        var executable = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Publication validation did not start.");
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }

        var diagnostics = await stderr;
        Assert.True(process.ExitCode == 0, $"Publication tool exited {process.ExitCode}. {diagnostics}");
        return await stdout;
    }
}
