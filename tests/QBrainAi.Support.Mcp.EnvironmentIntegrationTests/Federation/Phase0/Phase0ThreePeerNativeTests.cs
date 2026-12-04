using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Applies the shared provisioning contract to the native three-peer Nuke fixture.</summary>
/// <remarks>
/// 2026-12-04: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. Retain actual starts and stops alongside readbacks
/// of an unrelated standalone SQLite project's mapping and data.
/// </remarks>
/// <param name="output">Native evidence paths recorded in the integration TRX.</param>
[Trait("Category", "Integration")]
public sealed class Phase0ThreePeerNativeTests(ITestOutputHelper output)
{
    /// <summary>Runs the same disposable provisioning proof on each lab platform.</summary>
    [Fact]
    public async Task NukeProvisionsAndStopsThreeIndependentPeers()
    {
        var repository = Environment.GetEnvironmentVariable("MCP_REPOSITORY_ROOT");
        Assert.False(string.IsNullOrWhiteSpace(repository));
        var run = Path.Combine(repository, "TestResults", "task008-peer-" + Guid.NewGuid().ToString("N"));
        var witness = Path.Combine(run, "unrelated");
        var evidence = Path.Combine(run, "dolt-native-binding-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(witness);
        var expected = SeedUnrelatedProject(witness);
        var cancellation = TestContext.Current.CancellationToken;
        await ObserveAsync(repository, evidence, cancellation);

        var path = Path.Combine(evidence, "three-peer-observations.json");
        var bytes = await File.ReadAllBytesAsync(path, cancellation);
        var receipt = JsonSerializer.Deserialize<ThreePeerObservation>(bytes, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(receipt);
        Assert.Equal(Environment.MachineName, receipt.Host);
        Assert.Empty(receipt.Errors);
        Assert.Equal(3, receipt.Unrelated.Length);
        foreach (var snapshot in receipt.Unrelated)
            Assert.Equal(expected.OrderBy(pair => pair.Key, StringComparer.Ordinal),
                snapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal));
        Phase0FixtureProvisioningContract.AssertIsolatedThreePeerLifecycle(new Readback(receipt), run);
        output.WriteLine($"Task 008 native peer observation {path}, SHA256 {Convert.ToHexString(SHA256.HashData(bytes))}");
    }

    /// <summary>Creates an independent local SQLite project and records the initial physical byte fingerprints.</summary>
    /// <param name="directory">The witness directory beside, and outside, the peer fixture.</param>
    /// <returns>Initial mapping and SQLite fingerprints.</returns>
    private static Dictionary<string, string> SeedUnrelatedProject(string directory)
    {
        const string databaseName = "unrelated.sqlite";
        const string providerName = "provider.json";
        var database = Path.Combine(directory, databaseName);
        var provider = Path.Combine(directory, providerName);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE workspace_witness (value TEXT NOT NULL); INSERT INTO workspace_witness VALUES ('unrelated SQLite project');";
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        File.WriteAllBytes(provider, JsonSerializer.SerializeToUtf8Bytes(new
        {
            projectId = "FED-ATLAS-UNRELATED",
            provider = "SQLite",
            dataSource = databaseName
        }));
        return new(StringComparer.Ordinal)
        {
            [providerName] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(provider))),
            [databaseName] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(database)))
        };
    }

    /// <summary>Invokes the existing native Nuke harness in its three-peer observation mode.</summary>
    /// <param name="repository">The checkout supplying the Nuke and Dolt inputs.</param>
    /// <param name="evidence">The fresh artifact directory under the test run.</param>
    /// <param name="cancellation">The test runner cancellation token.</param>
    private async Task ObserveAsync(string repository, string evidence, CancellationToken cancellation)
    {
        var script = Path.Combine(repository, "tests", "NukeBuild.IntegrationTests", "Fixtures", "Measure-DoltTestInstance.ps1");
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh")
        {
            WorkingDirectory = repository,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script,
                     "-RepositoryRoot", repository, "-EvidenceRoot", evidence, "-ThreePeerFixture" })
            start.ArgumentList.Add(argument);
        output.WriteLine($"Task 008 native fixture evidence directory {evidence}");
        using var process = Process.Start(start);
        Assert.NotNull(process);
        var stdout = process.StandardOutput.ReadToEndAsync(cancellation);
        var stderr = process.StandardError.ReadToEndAsync(cancellation);
        await process.WaitForExitAsync(cancellation);
        Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
    }

    /// <summary>Retains the observed peers, teardown, witness states and any operation errors.</summary>
    /// <param name="Host">The machine that ran the fixture.</param>
    /// <param name="Running">Peer observations while all three servers were live.</param>
    /// <param name="Stopped">Peer observations after the verified stop commands.</param>
    /// <param name="Unrelated">Independent mapping and SQLite file fingerprints at each lifecycle boundary.</param>
    /// <param name="Errors">Native operation errors.</param>
    private sealed record ThreePeerObservation(string Host, Phase0FixturePeer[] Running, Phase0FixturePeer[] Stopped,
        Dictionary<string, string>[] Unrelated, string[] Errors);

    /// <summary>Replays the separately collected native observations through the existing fixture contract.</summary>
    /// <param name="observation">The retained fixture and witness observations.</param>
    private sealed class Readback(ThreePeerObservation observation) : IPhase0FixtureProvisioningProbe
    {
        private int index;

        /// <inheritdoc />
        public IReadOnlyDictionary<string, string> ReadUnrelatedProjects() => observation.Unrelated[index++];

        /// <inheritdoc />
        public IReadOnlyList<Phase0FixturePeer> Provision(string runRoot) => observation.Running;

        /// <inheritdoc />
        public IReadOnlyList<Phase0FixturePeer> StopAndRead() => observation.Stopped;
    }
}