using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Records the real Windows provider and durable poll operations for the B10 workload.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007, plan section 5 B10; FR-MCP-179 ac-PollReadDoesNotAcknowledge,
/// TR-MCP-FEDERATION-006/013 and TEST-MCP-227/234. Native TLS evidence is collected on these same owned data.
/// 2026-12-04: TR-MCP-FEDERATION-006/013, TEST-MCP-227/234, ac-StartIsolatedDoltTestInstance.
/// Uses the same nine-commit storage baseline and three recorded polls on Linux.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsScaleTests(ITestOutputHelper output)
{
    /// <summary>Saves and queries all 100 rows, commits native history, and reopens durable polls without acknowledgment.</summary>
    [Fact]
    public void CapturesOwnedSqlAndPollMeasurements()
    {
        Assert.Equal(OperatingSystem.IsWindows() ? "PAYTON-LEGION2" : "LAB-OMARCHY", Environment.MachineName, ignoreCase: true);
        var nodeOwner = Require("QBRAIN_PHASE0_TASK007_NODE_A_OWNERSHIP");
        var hubOwner = Require("QBRAIN_PHASE0_TASK007_HUB_OWNERSHIP");
        Assert.NotEqual(Path.GetFullPath(nodeOwner), Path.GetFullPath(hubOwner), StringComparer.OrdinalIgnoreCase);
        var captureRoot = new DirectoryInfo(Require("QBRAIN_PHASE0_TASK007_CAPTURE_ROOT"));
        Assert.True(captureRoot.Exists);
        Assert.False(captureRoot.Attributes.HasFlag(FileAttributes.ReparsePoint));
        Assert.Empty(captureRoot.EnumerateFileSystemInfos());

        var store = new Phase0Task007ScaleStorage(new(nodeOwner), new(hubOwner));
        store.Prepare();
        var samples = new List<Phase0ScaleSample>();
        var baselineHistory = store.CountHistory();
        var dataBefore = new FileInfo(store.ReadControlFile()).Length;
        var versionedRoot = new DirectoryInfo(Path.Combine(Path.GetDirectoryName(nodeOwner)!, "data", store.ReadDatabaseName(), ".dolt", "noms"));
        var historyBefore = CountBytes(versionedRoot);
        var initialHead = store.ReadHead();
        var rowDigests = new List<string>();
        var pollDigests = new List<string>();
        var heads = new List<string>();
        string? failureType = null;

        try
        {
            Assert.Equal(6, baselineHistory);
            for (var ordinal = 1; ordinal <= 3; ordinal++)
            {
                var version = ordinal + 4;
                var priorHead = store.ReadHead();
                var priorHistory = store.CountHistory();
                Measure(samples, "save", ordinal, () => store.Save(version));
                Assert.Equal(priorHead, store.ReadHead());
                Assert.Equal(priorHistory, store.CountHistory());
                Measure(samples, "query", ordinal, () => rowDigests.Add(store.Query(version)));
                Measure(samples, "commit", ordinal, () => store.Commit($"B10 measured {ordinal}"));
                heads.Add(store.ReadHead());
                Assert.Equal(priorHistory + 1, store.CountHistory());

                var subscriber = Phase0Task007ScaleStorage.Peers[ordinal - 1];
                var beforePoll = Hash(store.ReadControlFile());
                Measure(samples, "poll", ordinal, () => pollDigests.Add(Phase0Task007ScaleStorage.Digest(store.Poll(subscriber))));
                Assert.Equal(beforePoll, Hash(store.ReadControlFile()));
            }

            Assert.Equal(9, store.CountHistory());
            Assert.Equal(3, rowDigests.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(3, pollDigests.Distinct(StringComparer.Ordinal).Count());
            store.ExportBaseline(captureRoot.CreateSubdirectory("baseline-objects"));
        }
        catch (Exception error)
        {
            failureType = error.GetType().Name;
            throw;
        }
        finally
        {
            var retained = new
            {
                Host = Environment.MachineName,
                FixtureHash = Phase0Task007ScaleStorage.WorkloadHash(),
                Samples = samples.ToArray(),
                InitialDoltHead = initialHead,
                InitialHistoryCount = baselineHistory,
                FinalOwnedSqlHeads = heads,
                RowDigests = rowDigests,
                PollDigests = pollDigests,
                ControlBefore = dataBefore,
                ControlAfter = new FileInfo(store.ReadControlFile()).Length,
                StoreObjectsBefore = historyBefore,
                StoreObjectsAfter = CountBytes(versionedRoot),
                Processes = new[] { InspectProcess(hubOwner), InspectProcess(nodeOwner) },
                FailureType = failureType
            };
            var receipt = Path.Combine(captureRoot.FullName, "sql-and-poll-observations.json");
            using var stream = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(stream, retained, new JsonSerializerOptions { WriteIndented = true });
            output.WriteLine("Raw owned SQL and control observations: {0}", receipt);
        }
    }

    /// <summary>Records elapsed wall time for both successful and failed native operation attempts.</summary>
    private static void Measure(List<Phase0ScaleSample> samples, string operation, int ordinal, Action action)
    {
        var start = Stopwatch.GetTimestamp();
        var succeeded = false;
        try
        {
            action();
            succeeded = true;
        }
        finally
        {
            samples.Add(new(operation, ordinal, Stopwatch.GetElapsedTime(start).TotalMilliseconds, succeeded));
        }
    }

    /// <summary>Reads actual file bytes under one dedicated Noms object directory.</summary>
    private static long CountBytes(DirectoryInfo root) => root.EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);

    /// <summary>Hashes an observation file from disk independently of the store operation.</summary>
    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>Reads working-set and CPU measurements from the owned SQL process.</summary>
    private static object InspectProcess(string ownershipPath)
    {
        using var receipt = JsonDocument.Parse(File.ReadAllText(ownershipPath));
        var id = receipt.RootElement.GetProperty("processId").GetInt32();
        using var process = Process.GetProcessById(id);
        return new { ProcessId = id, PeakWorkingSet = process.PeakWorkingSet64, CpuMilliseconds = process.TotalProcessorTime.TotalMilliseconds };
    }

    /// <summary>Reads a path the authorized Windows runner supplies explicitly.</summary>
    private static string Require(string variable) => Environment.GetEnvironmentVariable(variable)
        ?? throw new InvalidOperationException($"Set {variable} to this run's exact owned path.");
}
