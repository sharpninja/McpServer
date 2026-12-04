using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using NukeBuild.Tests;
using Xunit;
using static NukeBuild.Tests.DoltPrivateResultDeleteContract;

namespace NukeBuild.IntegrationTests;

/// <summary>Binds the F03 private-result deletion test to real Windows file sharing and the Dolt runner.</summary>
/// <remarks>2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
/// The test invokes the production result handoff seam. The outer Nuke Start target is outside this measurement.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class DoltPrivateResultDeleteNativeBindingTests
{
    private const string Runner = "tools/powershell/federation/Invoke-DoltTestInstance.ps1";
    private const string Observer = "tests/NukeBuild.IntegrationTests/Fixtures/Measure-DoltPrivateResultScope.ps1";

    /// <summary>Proves that a sharing violation after Confirm never publishes and drains only the exact run.</summary>
    [Fact]
    public void AfterConfirmSharingViolationAbandonsExactRunBeforePublication()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("This integration test requires Windows file sharing and Job Objects.");
        MeasureWindows();
    }

    /// <summary>Executes a scoped handoff and recovers both fixtures even if observation fails.</summary>
    [SupportedOSPlatform("windows")]
    private static void MeasureWindows()
    {
        using var caller = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        var owner = Assert.IsType<SecurityIdentifier>(identity.User).Value;
        Assert.False(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));

        var repository = DoltTestInstanceNativeBindingTests.FindRepositoryRoot();
        var results = Path.Combine(repository, "TestResults");
        Assert.False(Directory.Exists(results) && new DirectoryInfo(results).Attributes.HasFlag(FileAttributes.ReparsePoint));
        var evidence = Path.Combine(results, $"dolt-private-result-denial-{Guid.NewGuid():N}");
        Assert.False(Directory.Exists(evidence));
        var selectedRoot = PrepareFixture(repository, evidence, "selected");
        var siblingRoot = PrepareFixture(repository, evidence, "sibling");
        var scope = new Scope(selectedRoot, Guid.NewGuid().ToString("N"), Path.Combine(selectedRoot, "private-result.tmp"),
            caller.Id, caller.StartTime.ToUniversalTime().Ticks, owner);
        var cancellation = TestContext.Current.CancellationToken;

        try
        {
            RunRunner(siblingRoot, "Start", "sibling-start", [], 180_000, cancellation);
            var sibling = ReadActive(siblingRoot, null, "Ready");
            var siblingNative = Observe(repository, siblingRoot, sibling, "sibling-before", true, cancellation);
            using var siblingHandles = new ObservedProcesses(siblingNative.Members);
            try
            {
                var siblingBefore = QuerySibling(siblingRoot, sibling, "sibling-before", cancellation);
                var actual = ObserveHandoff(repository, scope, siblingBefore, sibling, siblingRoot, cancellation);
                AssertDeleteDenial(scope, actual);
            }
            finally
            {
                // The independent sibling is still running until this test's separate ordinary Stop.
                if (ReadActiveOrNull(siblingRoot, null, "Ready") is { } remaining)
                {
                    Assert.Equal(sibling, remaining);
                    RunRunner(siblingRoot, "Stop", "sibling-stop", ["-ProcessId", Number(sibling.ProcessId)], 30_000, CancellationToken.None);
                }
                var stopped = ReadJournal(siblingRoot, sibling.RunId);
                Assert.Equal(sibling with { State = "Stopped" }, stopped);
                Assert.Equal(siblingNative.Members.OrderBy(member => member.Id),
                    siblingHandles.Exited().OrderBy(member => member.Id));
                var after = Observe(repository, siblingRoot, stopped, "sibling-stopped", false, CancellationToken.None);
                Assert.True(after.JobGone);
                Assert.Empty(after.Listeners);
            }
        }
        finally
        {
            // Failure fallback is excluded from the observation and has a separately named transcript.
            try
            {
                var pending = ReadActiveOrNull(selectedRoot, scope.InvocationId, "Starting", "Prepared", "Ready");
                if (pending is not null)
                {
                    Assert.Equal(scope.CallerId, pending.CallerId);
                    Assert.Equal(scope.CallerBirth, pending.CallerBirth);
                    Assert.Equal(scope.Owner, pending.Owner);
                    RunRunner(selectedRoot, "Abandon", "emergency-abandon", PrivateArguments(scope, null), 30_000, CancellationToken.None);
                    Assert.Equal("Failed", ReadJournal(selectedRoot, pending.RunId).State);
                }
            }
            finally
            {
                if (ReadActiveOrNull(siblingRoot, null, "Ready") is { } survivor)
                {
                    Assert.Equal(scope.Owner, survivor.Owner);
                    RunRunner(siblingRoot, "Stop", "emergency-sibling-stop", ["-ProcessId", Number(survivor.ProcessId)],
                        30_000, CancellationToken.None);
                    Assert.Equal("Stopped", ReadJournal(siblingRoot, survivor.RunId).State);
                }
                if (File.Exists(scope.ResultPath))
                    File.Delete(scope.ResultPath);
            }
        }
    }

    /// <summary>Collects real ordered handoff operations, Windows sharing error, journals and exact process readbacks.</summary>
    private static Observation ObserveHandoff(string repository, Scope scope, Sibling siblingBefore, Journal sibling,
        string siblingRoot, CancellationToken cancellation)
    {
        var steps = new List<string>();
        var requests = new List<Request>();
        var output = new List<string>();
        Journal? prepared = null, ready = null, terminal = null;
        NativeState? readyNative = null, afterNative = null;
        ObservedProcesses? selectedHandles = null;
        Exception? deleteError = null;
        string? preparedBytes = null, heldBytes = null, bytesAfter = null;
        var holderOpenAtFailure = false;
        const FileAccess holderAccess = FileAccess.Read;
        const FileShare holderShare = FileShare.ReadWrite;
        using (new FileStream(scope.ResultPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
        }

        try
        {
            Exception? handoffError;
            using (var holder = new FileStream(scope.ResultPath, FileMode.Open, holderAccess, holderShare))
            {
                handoffError = Record.Exception(() => global::Build.RunDoltResultHandoff("Start", scope.ResultPath, scope.InvocationId,
                    (operation, path, invocation, timeout) =>
                    {
                        steps.Add(operation);
                        requests.Add(new Request(operation, scope.FixtureRoot, invocation ?? "", path, scope.CallerId));
                        Assert.Contains(operation, new[] { "Start", "Confirm", "Abandon" });
                        Assert.Equal(scope.InvocationId, invocation);
                        Assert.Equal(operation == "Abandon" ? null : scope.ResultPath, path);
                        var result = RunRunner(scope.FixtureRoot, operation, operation, PrivateArguments(scope, path), timeout,
                            operation == "Abandon" ? CancellationToken.None : cancellation);
                        output.AddRange(SelectorLines(result.Stdout));
                        switch (operation)
                        {
                            case "Start":
                                prepared = ReadActive(scope.FixtureRoot, scope.InvocationId, "Prepared");
                                RetainJournalBytes(scope.FixtureRoot, prepared.RunId, "prepared");
                                break;
                            case "Confirm":
                                ready = ReadJournal(scope.FixtureRoot, Assert.IsType<Journal>(prepared).RunId);
                                RetainJournalBytes(scope.FixtureRoot, ready.RunId, "ready");
                                readyNative = Observe(repository, scope.FixtureRoot, ready, "ready", true, cancellation);
                                selectedHandles = new ObservedProcesses(readyNative.Members);
                                break;
                            case "Abandon":
                                if (prepared is not null)
                                {
                                    terminal = ReadJournal(scope.FixtureRoot, prepared.RunId);
                                    RetainJournalBytes(scope.FixtureRoot, terminal.RunId, "terminal");
                                    bytesAfter = ReadResultBytes(scope.ResultPath);
                                    afterNative = Observe(repository, scope.FixtureRoot, terminal, "terminal", false, CancellationToken.None);
                                }
                                break;
                        }
                    },
                    path =>
                    {
                        steps.Add("Read");
                        Assert.Equal(scope.ResultPath, path);
                        preparedBytes = ReadResultBytes(path);
                        using var document = JsonDocument.Parse(Convert.FromBase64String(preparedBytes));
                        var selectors = document.RootElement;
                        Assert.Equal(Assert.IsType<Journal>(prepared).Port, selectors.GetProperty("port").GetInt32());
                        Assert.Equal(prepared!.ProcessId, selectors.GetProperty("processId").GetInt32());
                        return selectors.Clone();
                    },
                    path =>
                    {
                        steps.Add("Delete");
                        Assert.Equal(scope.ResultPath, path);
                        try
                        {
                            File.Delete(path);
                        }
                        catch (IOException exception)
                        {
                            deleteError = exception;
                            holderOpenAtFailure = !holder.SafeFileHandle.IsClosed && !holder.SafeFileHandle.IsInvalid;
                            holder.Position = 0;
                            using var held = new MemoryStream();
                            holder.CopyTo(held);
                            heldBytes = Convert.ToBase64String(held.ToArray());
                            throw;
                        }
                    },
                    selectors => output.Add(selectors.GetRawText())));
            }

            File.Delete(scope.ResultPath);
            var nativeBefore = Assert.IsType<NativeState>(readyNative);
            var nativeAfter = Assert.IsType<NativeState>(afterNative);
            var verifiedSibling = ReadJournal(siblingRoot, sibling.RunId);
            Assert.Equal(sibling, verifiedSibling);
            Observe(repository, siblingRoot, verifiedSibling, "sibling-after", true, cancellation);
            var siblingAfter = QuerySibling(siblingRoot, verifiedSibling, "sibling-after", cancellation);
            var terminalRun = Assert.IsType<Journal>(terminal);
            var comparison = new Observation([..steps], [..requests], prepared, ready, terminalRun,
                new Deletion(scope.ResultPath, holderAccess, holderShare, holderOpenAtFailure,
                    preparedBytes ?? "", heldBytes ?? "", bytesAfter ?? "", deleteError, handoffError, !File.Exists(scope.ResultPath)),
                [..output], nativeBefore.Members, Assert.IsType<ObservedProcesses>(selectedHandles).Exited(),
                nativeAfter.JobGone, nativeBefore.Listeners.SingleOrDefault()?.ProcessId, nativeAfter.Listeners.Select(row => row.ProcessId).ToArray(),
                Directory.Exists(Path.Combine(terminalRun.RunRoot, "data")), ReadServerLog(terminalRun.RunRoot),
                siblingBefore, siblingAfter, nativeBefore.KernelJob);
            File.WriteAllText(Path.Combine(scope.FixtureRoot, "observation.json"), JsonSerializer.Serialize(new
            {
                scope, comparison.Steps, comparison.Requests, comparison.Prepared, comparison.Ready, comparison.Terminal,
                comparison.PublishedResults, comparison.JobMembersBefore, comparison.ExitedMembers, comparison.JobGone, comparison.KernelJob,
                comparison.ReadyListenerOwner, comparison.SelectedListenersAfter, comparison.RetainedData, comparison.RetainedServerLog,
                siblingBefore, siblingAfter, comparison.File.Path, comparison.File.HolderAccess,
                comparison.File.HolderShare, comparison.File.HolderOpenAtFailure, comparison.File.PreparedBytes,
                comparison.File.HeldBytesAtFailure, comparison.File.PathBytesAfterAbandon, comparison.File.RemovedAfterRelease,
                deleteError = deleteError?.GetType().FullName, deleteHResult = deleteError?.HResult,
                handoffError = handoffError?.GetType().FullName, handoffHResult = handoffError?.HResult,
                originalErrorPreserved = deleteError is not null && ReferenceEquals(deleteError, handoffError)
            }, new JsonSerializerOptions { WriteIndented = true }));
            return comparison;
        }
        finally
        {
            selectedHandles?.Dispose();
        }
    }

    /// <summary>Copies the pinned runner source set into a new test-owned root.</summary>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    /// Stage the runner's store dependency and allow independent byte-for-byte verification.</remarks>
    internal static string PrepareFixture(string repository, string evidence, string name)
    {
        var fixture = Path.Combine(evidence, name);
        var relative = Path.GetDirectoryName(Runner)!;
        var destination = Directory.CreateDirectory(Path.Combine(fixture, relative)).FullName;
        foreach (var file in new[] { "Invoke-DoltTestInstance.ps1", "Invoke-DoltTestInstanceWorker.ps1",
                     "DoltTestInstanceProcess.ps1", "DoltTestInstanceStore.ps1", "DoltTestNativeContainment.cs" })
            File.Copy(Path.Combine(repository, relative, file), Path.Combine(destination, file));
        return fixture;
    }

    /// <summary>Invokes one actual runner command and retains its unmodified streams.</summary>
    private static BoundedProcessResult RunRunner(string root, string operation, string label, string[] arguments,
        int timeout, CancellationToken cancellation) =>
        RunAndRecord(root, label, "pwsh.exe", ["-NoLogo", "-NoProfile", "-NonInteractive", "-File", Path.Combine(root, Runner),
            "-Operation", operation, "-RepositoryRoot", root, ..arguments], timeout, cancellation);

    /// <summary>Builds exactly the private arguments supplied by the handoff callback.</summary>
    private static string[] PrivateArguments(Scope scope, string? path) => path is null
        ? ["-InvocationId", scope.InvocationId, "-CallerProcessId", Number(scope.CallerId)]
        : ["-InvocationId", scope.InvocationId, "-CallerProcessId", Number(scope.CallerId), "-ResultPath", path];

    /// <summary>Runs a bounded ordinary invocation and retains its exact streams in the fixture.</summary>
    private static BoundedProcessResult RunAndRecord(string root, string label, string executable, string[] arguments, int timeout,
        CancellationToken cancellation, bool doltSql = false)
    {
        var start = new ProcessStartInfo(executable) { WorkingDirectory = root, CreateNoWindow = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        if (doltSql)
            start.Environment["DOLT_DISABLE_EVENT_FLUSH"] = "1";
        var result = BoundedProcess.Run(start, TimeSpan.FromMilliseconds(timeout), cancellation);
        File.WriteAllText(Path.Combine(root, label + ".stdout.txt"), result.Stdout);
        File.WriteAllText(Path.Combine(root, label + ".stderr.txt"), result.Stderr);
        Assert.True(result.ExitCode == 0, $"{label} returned {result.ExitCode}: {result.Stderr}");
        return result;
    }

    /// <summary>Checks SQL using the independently pinned exact sibling image and recorded listener.</summary>
    private static Sibling QuerySibling(string root, Journal journal, string label, CancellationToken cancellation)
    {
        Assert.Equal("Ready", journal.State);
        Assert.True(journal.Published);
        var image = Path.Combine(Registry(root), "runtime", "dolt-windows-amd64", "bin", "dolt.exe");
        using (var imageStream = File.OpenRead(image))
            Assert.Equal("6738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A",
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(imageStream)));
        var result = RunAndRecord(root, label, image,
            ["--host", "127.0.0.1", "--port", Number(journal.Port), "--no-tls", "sql", "-q", "SELECT 1 AS ready", "-r", "csv"],
            15_000, cancellation, doltSql: true);
        using var process = Process.GetProcessById(journal.ProcessId);
        Assert.False(process.HasExited);
        var birth = process.StartTime.ToUniversalTime().Ticks;
        Assert.Equal(journal.ProcessBirth, birth);
        return new Sibling(journal.RunId, new Member(process.Id, birth), journal.Port,
            result.Stdout.ReplaceLineEndings("\n").TrimEnd('\n') == "ready\n1" ? 1 : 0);
    }

    /// <summary>Queries only the selected Windows run's job, stable members and listener port.</summary>
    private static NativeState Observe(string repository, string root, Journal journal, string label, bool ready,
        CancellationToken cancellation)
    {
        var result = RunAndRecord(root, $"inspect-{label}", "pwsh.exe",
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-File", Path.Combine(repository, Observer),
             "-RepositoryRoot", repository, "-FixtureRoot", root, "-RunId", journal.RunId, "-Phase", ready ? "Ready" : "Terminal"],
            30_000, cancellation);
        return Assert.IsType<NativeState>(JsonSerializer.Deserialize<NativeState>(result.Stdout));
    }

    /// <summary>Finds the single active record with the required scope, or reports that no match exists.</summary>
    private static Journal? ReadActiveOrNull(string root, string? invocation, params string[] states)
    {
        var registry = Registry(root);
        if (!Directory.Exists(registry))
            return null;
        var candidates = Directory.EnumerateDirectories(registry)
            .Select(directory => Path.GetFileName(directory))
            .Where(id => id.Length == 32 && Guid.TryParseExact(id, "N", out _) && File.Exists(JournalPath(root, id)));
        return candidates.Select(id => ReadJournal(root, id))
            .SingleOrDefault(entry => states.Contains(entry.State) && (invocation is null || entry.InvocationId == invocation));
    }

    /// <summary>Requires an exact outcome before using its run identity for subsequent observations.</summary>
    private static Journal ReadActive(string root, string? invocation, params string[] states) =>
        Assert.IsType<Journal>(ReadActiveOrNull(root, invocation, states));

    /// <summary>Reads the exact on-disk journal and validates its location against the requested run.</summary>
    private static Journal ReadJournal(string root, string id)
    {
        Assert.Matches("^[0-9a-f]{32}$", id);
        var path = JournalPath(root, id);
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var value = document.RootElement;
        Assert.Equal(id, value.GetProperty("runId").GetString());
        Assert.Equal(Path.GetDirectoryName(path), value.GetProperty("root").GetString(), ignoreCase: true);
        return new Journal(id, value.GetProperty("root").GetString()!, value.GetProperty("invocation").GetString()!,
            value.GetProperty("callerId").GetInt32(), value.GetProperty("callerBirth").GetInt64(), value.GetProperty("owner").GetString()!,
            value.GetProperty("state").GetString()!, value.GetProperty("published").GetBoolean(),
            value.TryGetProperty("failure", out var failure) ? failure.GetString() : null, value.GetProperty("port").GetInt32(),
            value.GetProperty("processId").GetInt32(), value.GetProperty("birth").GetInt64());
    }

    /// <summary>Retains the exact original bytes before the next handoff step can replace the journal.</summary>
    private static void RetainJournalBytes(string root, string run, string label) =>
        File.Copy(JournalPath(root, run), Path.Combine(root, $"{label}.ownership.json"));

    /// <summary>Measures the durable Windows log in the independently verified terminated run's directory.</summary>
    private static ServerLogObservation? ReadServerLog(string runRoot)
    {
        var log = new FileInfo(Path.Combine(runRoot, "server.log"));
        if (!log.Exists)
            return null;
        var linked = log.Attributes.HasFlag(FileAttributes.ReparsePoint);
        return new ServerLogObservation(log.FullName, linked ? 0 : log.Length, linked);
    }

    /// <summary>Returns the exact private-result bytes without accounting for terminal file removal.</summary>
    private static string ReadResultBytes(string path) => Convert.ToBase64String(File.ReadAllBytes(path));

    /// <summary>Returns any independently emitted private-runner selector records in addition to publication callbacks.</summary>
    private static IEnumerable<string> SelectorLines(string output)
    {
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.StartsWith('{'))
                continue;
            JsonDocument? document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                continue;
            }
            using (document)
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    (document.RootElement.TryGetProperty("port", out _) || document.RootElement.TryGetProperty("processId", out _)))
                    yield return line;
        }
    }

    /// <summary>Registry beneath the test-owned fixture, separate from the parent checkout.</summary>
    private static string Registry(string root) => Path.Combine(root, "TestResults", "dolt-test-instances");

    /// <summary>Ownership journal path for an independently validated run identifier.</summary>
    private static string JournalPath(string root, string run) => Path.Combine(Registry(root), run, "ownership.json");

    /// <summary>Formats a process or network selector for the native argument vector.</summary>
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>One Windows listener measured by its actual owner and local address.</summary>
    private sealed record Listener(int ProcessId, string Address);

    /// <summary>Windows kernel evidence from the selected job and listener port.</summary>
    private sealed record NativeState(Member[] Members, bool JobGone, Listener[] Listeners, KernelJobInventory? KernelJob);

    /// <summary>Retains handles to the exact live memberships through compensation without holding the Job Object open.</summary>
    private sealed class ObservedProcesses : IDisposable
    {
        private readonly List<(Member Identity, Process Handle)> handles = [];

        /// <summary>Opens each measured process handle and rejects reused or exited members.</summary>
        internal ObservedProcesses(Member[] members)
        {
            try
            {
                foreach (var member in members)
                {
                    var process = Process.GetProcessById(member.Id);
                    handles.Add((member, process));
                    Assert.False(process.SafeHandle.IsInvalid);
                    Assert.False(process.HasExited);
                    Assert.Equal(member.Birth, process.StartTime.ToUniversalTime().Ticks);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Reads termination state from each originally opened process handle.</summary>
        internal Member[] Exited() => handles.Where(entry => entry.Handle.HasExited).Select(entry => entry.Identity).ToArray();

        /// <summary>Closes observation handles without signaling any process.</summary>
        public void Dispose()
        {
            foreach (var entry in handles)
                entry.Handle.Dispose();
        }
    }
}