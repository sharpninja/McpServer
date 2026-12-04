using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Exercises the unchanged B10 assertions against retained SQL, control and native TLS observations.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007, plan section 5 B10; FR-MCP-179/185, TR-MCP-FEDERATION-006/012/013,
/// TEST-MCP-227/233/234. This input-sized experiment establishes no service-level claim.
/// 2026-12-04: FR-MCP-185 ac-UnknownCertificatePinRejected, TR-MCP-FEDERATION-012 and TEST-MCP-233.
/// Uses the same B10 report checks with the native Linux transport and the measured Linux SQL baseline.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsScaleReportTests(ITestOutputHelper output)
{
    /// <summary>Publishes the measured relation, fetches it on three owned peers, and reports all actual samples.</summary>
    [Fact]
    public void RetainsExactSqlAndTlsSamplesInTheMeasuredScaleReport()
    {
        var probe = new NativeScaleProbe(output);
        var scope = new Phase0OperationsInputs(Phase0Task007ScaleStorage.WorkloadHash(), probe.MemoryBudget,
            probe.StorageBudget, "", "", null!, ""); // B12 fields are outside this B10 assertion.
        var host = OperatingSystem.IsWindows() ? "PAYTON-LEGION2" : "LAB-OMARCHY";
        Phase0OperationsReadinessContract.AssertScale(probe, host, scope);
        Assert.Equal(0, probe.UnsuccessfulOperations);
    }

    /// <summary>Runs the isolated transport adapter and rereads the raw measurement sources independently.</summary>
    private sealed class NativeScaleProbe(ITestOutputHelper output) : IPhase0OperationsReadinessProbe
    {
        private readonly string root = Require("QBRAIN_PHASE0_TASK007_CAPTURE_ROOT");
        private readonly string expectedStorageHash = Require("QBRAIN_PHASE0_TASK007_STORAGE_HASH");

        /// <summary>Gets the frozen per-process experiment safety input in bytes.</summary>
        internal long MemoryBudget { get; } = ReadBudget("QBRAIN_PHASE0_TASK007_MEMORY_BUDGET");

        /// <summary>Gets the frozen input-sized source storage budget in bytes.</summary>
        internal long StorageBudget { get; } = ReadBudget("QBRAIN_PHASE0_TASK007_STORAGE_BUDGET");

        /// <summary>Gets the real report's failed-attempt count.</summary>
        internal int UnsuccessfulOperations { get; private set; }

        /// <inheritdoc />
        public void Prepare(string host)
        {
            Assert.Equal(host, Environment.MachineName, ignoreCase: true);
            Assert.Equal(expectedStorageHash, Hash(FilePath("sql-and-poll-observations.json")));
            Assert.False(Directory.Exists(FilePath("transport")), "Transport evidence must be fresh for this run.");
        }

        /// <inheritdoc />
        public Phase0ScaleReport RunScale()
        {
            StartTransport();
            var raw = ReadScaleCapture();
            var elapsed = raw.Samples.Select(sample => sample.Milliseconds).Order().ToArray();
            UnsuccessfulOperations = raw.Samples.Count(sample => !sample.Succeeded);
            var report = new Phase0ScaleReport(raw, raw.DataAfter - raw.DataBefore, raw.HistoryAfter - raw.HistoryBefore,
                Percentile(elapsed, 0.50), Percentile(elapsed, 0.95), elapsed.Max(), UnsuccessfulOperations,
                raw.PeakMemory > raw.MemoryBudget || (decimal)raw.DataAfter + raw.HistoryAfter > raw.StorageBudget,
                raw.Rows, raw.Commits, raw.Subscribers, ClaimsSla: false);
            var path = FilePath("b10-report.json");
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(stream, report, new JsonSerializerOptions { WriteIndented = true });
            output.WriteLine("B10 report on {0}: {1}", Environment.MachineName, path);
            return report;
        }

        /// <inheritdoc />
        public Phase0ScaleCapture ReadScaleCapture()
        {
            using var storageDocument = Read("sql-and-poll-observations.json");
            using var transportDocument = Read("transport/transport-observations.json");
            var storage = storageDocument.RootElement;
            var transport = transportDocument.RootElement;
            Assert.Equal(expectedStorageHash, transport.GetProperty("storageReceiptSha256").GetString());
            Assert.Equal(transport.GetProperty("privateStageSha256").GetString(), Hash(FilePath("transport/private-stage.json")));
            Assert.Equal(transport.GetProperty("publicationSha256").GetString(), Hash(FilePath("transport/guarded-publication.json")));
            var finalSqlHead = storage.GetProperty("FinalOwnedSqlHeads").EnumerateArray().Last().GetString();
            Assert.Equal(finalSqlHead, transport.GetProperty("expectedParent").GetString());
            var measuredRows = storage.GetProperty("RowDigests").EnumerateArray().Last().GetString();
            Assert.Equal(measuredRows, transport.GetProperty("measuredRowsSha256").GetString());
            var publicHead = transport.GetProperty("publicHead").GetString();
            var samples = storage.GetProperty("Samples").Deserialize<List<Phase0ScaleSample>>()!;
            var processObservations = storage.GetProperty("Processes").EnumerateArray()
                .Select(item => (Peak: item.GetProperty("PeakWorkingSet").GetInt64(), Cpu: item.GetProperty("CpuMilliseconds").GetDouble())).ToList();
            var fetches = transport.GetProperty("fetches").EnumerateArray().ToArray();
            for (var index = 0; index < fetches.Length; index++)
            {
                var path = FilePath($"transport/fetch-{index + 1}.json");
                Assert.Equal(fetches[index].GetProperty("sha256").GetString(), Hash(path));
                using var document = JsonDocument.Parse(File.ReadAllBytes(path));
                var fetch = document.RootElement;
                var sample = fetch.GetProperty("sample");
                samples.Add(new(sample.GetProperty("operation").GetString()!, sample.GetProperty("ordinal").GetInt32(),
                    sample.GetProperty("milliseconds").GetDouble(), sample.GetProperty("succeeded").GetBoolean()));
                Assert.True(fetch.GetProperty("allOwnedProcessesExited").GetBoolean());
                Assert.False(fetch.GetProperty("fixtureCredentialsDetectedInCapturedOutput").GetBoolean());
                if (!sample.GetProperty("succeeded").GetBoolean())
                {
                    continue;
                }
                Assert.True(fetch.GetProperty("passed").GetBoolean());
                var observed = fetch.GetProperty("observations");
                Assert.Equal(finalSqlHead, observed.GetProperty("checkedOutHead").GetString());
                Assert.Equal(publicHead, observed.GetProperty("fetchedHead").GetString());
                Assert.Equal(measuredRows, observed.GetProperty("fetchedRowsSha256").GetString());
                processObservations.AddRange(observed.GetProperty("processUsage").EnumerateArray().Select(item =>
                    (item.GetProperty("peakWorkingSet").GetInt64(), item.GetProperty("cpuMilliseconds").GetDouble())));
            }

            var subscribers = storage.GetProperty("PollDigests").GetArrayLength();
            Assert.Equal(subscribers, fetches.Length);
            // The two storage buckets are disjoint. The SQL receipt observes SQLite and the original
            // versioned store before/after its native SQL workload. The publication receipt separately
            // records the published store bytes and the independently observed tenth native commit.
            return new(storage.GetProperty("Host").GetString()!, transport.GetProperty("rowCount").GetInt32(),
                transport.GetProperty("publicHistoryCount").GetInt32(), subscribers, 128, storage.GetProperty("FixtureHash").GetString()!,
                samples.ToArray(), storage.GetProperty("ControlBefore").GetInt64(), storage.GetProperty("ControlAfter").GetInt64(),
                storage.GetProperty("StoreObjectsBefore").GetInt64(), storage.GetProperty("StoreObjectsAfter").GetInt64(),
                processObservations.Max(process => process.Peak), processObservations.Sum(process => process.Cpu), MemoryBudget, StorageBudget);
        }

        /// <inheritdoc />
        public void RestoreOlderBackup() => throw new NotSupportedException("This probe measures B10 only.");

        /// <inheritdoc />
        public IReadOnlyList<Phase0RestoreCheckpoint>? ReadRestoreTrace() => throw new NotSupportedException("This probe measures B10 only.");

        /// <inheritdoc />
        public Phase0PublicTrust? ReadPublicTrust() => throw new NotSupportedException("This probe measures B10 only.");

        /// <inheritdoc />
        public Phase0SecretResponse? PreviewAndHandleDisclosure(string canary) => throw new NotSupportedException("This probe measures B10 only.");

        /// <summary>Uses an exact test-owned PowerShell runner with literal arguments and retained process output.</summary>
        private void StartTransport()
        {
            var start = new ProcessStartInfo(Require("QBRAIN_PHASE0_TASK007_PWSH"))
            {
                WorkingDirectory = root,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var argument in new[]
            {
                "-NoProfile", "-NonInteractive", "-File", Require("QBRAIN_PHASE0_TASK007_TRANSPORT_SCRIPT"),
                "-CaptureRoot", root, "-Task003Receipts", Require("QBRAIN_PHASE0_TASK007_TASK003_RECEIPTS"),
                "-Task003Runtime", Require("QBRAIN_PHASE0_TASK007_TASK003_RUNTIME"),
                "-Task003Helper", Require("QBRAIN_PHASE0_TASK007_TASK003_HELPER"),
                "-Dotnet", Require("QBRAIN_PHASE0_TASK007_DOTNET"),
                "-Pwsh", Require("QBRAIN_PHASE0_TASK007_PWSH"), "-StorageReceiptHash", expectedStorageHash
            })
            {
                start.ArgumentList.Add(argument);
            }

            using var child = Process.Start(start) ?? throw new InvalidOperationException("Cannot start owned B10 transport runner.");
            var stdout = child.StandardOutput.ReadToEndAsync();
            var stderr = child.StandardError.ReadToEndAsync();
            try
            {
                // Linux starts a PowerShell credential helper for each gRPC and object request.
                var timeoutMilliseconds = OperatingSystem.IsWindows() ? 180_000 : 600_000;
                if (!child.WaitForExit(timeoutMilliseconds))
                {
                    child.Kill(entireProcessTree: true);
                    child.WaitForExit(5_000);
                }
                Assert.True(child.HasExited);
            }
            finally
            {
                if (stdout.IsCompletedSuccessfully) File.WriteAllText(FilePath("transport.stdout.log"), stdout.Result);
                if (stderr.IsCompletedSuccessfully) File.WriteAllText(FilePath("transport.stderr.log"), stderr.Result);
            }
            Assert.True(child.ExitCode == 0, $"Owned transport runner exit {child.ExitCode}. See {FilePath("transport.stderr.log")}.");
        }

        /// <summary>Reads a retained, separately recorded raw capture.</summary>
        private JsonDocument Read(string name) => JsonDocument.Parse(File.ReadAllBytes(FilePath(name)));

        /// <summary>Resolves a fixed child name under this run's capture root.</summary>
        private string FilePath(string name) => Path.Combine(root, name);

        /// <summary>Calculates the nearest-rank percentile of the real samples.</summary>
        private static double Percentile(double[] sorted, double percentile) => sorted[(int)Math.Ceiling(sorted.Length * percentile) - 1];

        /// <summary>Hashes retained inputs using the complete file bytes.</summary>
        private static string Hash(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }

        /// <summary>Reads a nonzero experiment safety input.</summary>
        private static long ReadBudget(string name)
        {
            var value = long.Parse(Require(name), CultureInfo.InvariantCulture);
            Assert.True(value > 0);
            return value;
        }

        /// <summary>Reads a path or bound value supplied by the authorized test invocation.</summary>
        private static string Require(string name) => Environment.GetEnvironmentVariable(name)
            ?? throw new InvalidOperationException($"Set {name} for the exact current Windows B10 run.");
    }
}
