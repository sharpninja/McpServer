using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Reads disposable Git index/history and the separate failed preview response on Windows.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B12, FR-MCP-184 ac-ReceiptsAndLogsContainNoCredentials and
/// ac-CommitPreviewBlocksSecret, TR-MCP-FEDERATION-011, TEST-MCP-232. Only synthetic inputs enter this local fixture.
/// 2026-11-26: Retains the existing Git/refusal assertions and adds connected, independently calibrated B12 observers.
/// 2026-12-04: FR-MCP-184 ac-CommitPreviewBlocksSecret and ac-ReceiptsAndLogsContainNoCredentials,
/// TR-MCP-FEDERATION-011 and TEST-MCP-232. Run the same independently captured Git operations on Linux.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsGitPreviewTests(ITestOutputHelper output)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const string PayloadFile = "payload.txt";
    private const string ApprovedPayload = "approved preview fixture\n";

    /// <summary>Binds the unchanged mock-gated assertions to native Git captures and the independent refusal file.</summary>
    [Fact]
    public async Task CapturesEachGitOperationAndSeparateRejectedPreview()
    {
        var token = TestContext.Current.CancellationToken;
        var configuredRoot = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK007_GIT_PREVIEW_ROOT");
        var executable = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK007_GIT_PREVIEW_EXECUTABLE");
        Assert.False(string.IsNullOrWhiteSpace(configuredRoot), "Supply the run-owned Git capture root.");
        Assert.False(string.IsNullOrWhiteSpace(executable), "Supply the installed Git executable.");
        Assert.True(Path.IsPathFullyQualified(executable) && File.Exists(executable), "Git must use an explicit executable path.");
        var root = Path.GetFullPath(configuredRoot);
        Assert.True(Path.IsPathFullyQualified(configuredRoot) && Directory.Exists(root));
        var allowed = OperatingSystem.IsWindows() ? "E:\\Temp\\" : "/mnt/dev/";
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        Assert.StartsWith(allowed, root, comparison);
        for (var ancestor = new DirectoryInfo(root); ancestor is not null; ancestor = ancestor.Parent)
            Assert.False(ancestor.Attributes.HasFlag(FileAttributes.ReparsePoint), ancestor.FullName);
        var fixture = Path.Combine(root, "owned-git-preview-fixture");
        Assert.False(Directory.Exists(fixture), "The Git fixture directory must be new.");
        Directory.CreateDirectory(fixture);
        var repository = Directory.CreateDirectory(Path.Combine(fixture, "repository")).FullName;
        var template = Directory.CreateDirectory(Path.Combine(fixture, "empty-template")).FullName;
        var config = Path.Combine(fixture, "empty-global.gitconfig");
        await File.WriteAllTextAsync(config, "", Utf8, token);
        var git = new FixtureGit(executable, repository, template, config, token);
        var gitVersion = (await git.Run("--version")).Trim();
        await git.Run("init", "--quiet", "--object-format=sha1", "--initial-branch=fixture", $"--template={template}");
        Assert.Empty(await git.Run("remote"));
        var payloadPath = Path.Combine(repository, PayloadFile);
        await File.WriteAllTextAsync(payloadPath, "baseline preview fixture\n", Utf8, token);
        await git.Run("add", "--", PayloadFile);
        await git.Run("commit", "--quiet", "-m", "Baseline disposable preview fixture");

        var scanner = new ScannerLogObserver();
        ILogger<SessionLogSanitizer> scannerLogger = scanner;
        var sanitizer = new SessionLogSanitizer(
            Microsoft.Extensions.Options.Options.Create(new SessionLogSanitizationOptions()), scannerLogger);
        var canary = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var reference = Guid.NewGuid().ToString("N");
        var protectedValues = new Dictionary<string, string>(StringComparer.Ordinal) { [reference] = canary };
        var loads = 0;
        var previewPath = Path.Combine(fixture, "rejected-preview.json");
        using (File.Create(previewPath))
        {
            // The independent reader connects once, before any operation writes to the sink.
        }
        await using var previewReader = new FileStream(previewPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite, bufferSize: 1, useAsync: true);
        var boundaries = new List<Phase0PreviewBoundaryObservation>();
        scannerLogger.LogInformation("{Calibration}", Phase0WindowsPreviewBoundaryContract.BeforeCalibration);
        var captures = new[]
        {
            await RunAndObserve("command", includeProtectedCandidate: false),
            await RunAndObserve("retry", includeProtectedCandidate: false),
            await RunAndObserve("failure", includeProtectedCandidate: true)
        };
        scannerLogger.LogInformation("{Calibration}", Phase0WindowsPreviewBoundaryContract.AfterCalibration);
        var calibration = scanner.Events.Select(entry => entry.Message).ToArray();
        Phase0WindowsPreviewBoundaryContract.AssertCaptured(boundaries, calibration, canary);
        Phase0WindowsGitPreviewContract.AssertCaptured(captures, reference, canary);
        Assert.Equal(3, loads);
        Assert.Empty(await git.Run("remote"));

        var evidence = new
        {
            host = Environment.MachineName,
            gitVersion,
            gitExecutableSha256 = HashFile(executable),
            sanitizerAssemblySha256 = HashFile(typeof(SessionLogSanitizer).Assembly.Location),
            protectedReferenceLoads = loads,
            directory = fixture,
            records = captures,
            previewBoundaries = boundaries,
            scannerCalibrationOutsideOperations = scanner.Events,
            processes = git.Invocations
        };
        var retainedPath = Path.Combine(fixture, "observation.json");
        var retained = JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true });
        Assert.False(retained.Contains(canary, StringComparison.Ordinal), "The observation would expose the protected fixture.");
        await File.WriteAllTextAsync(retainedPath, retained, Utf8, token);
        output.WriteLine("Git {0} returned {1}/{2}/{3}, new history counts {4}/{5}/{6}, {7} child process exits. Observation {8}.",
            gitVersion, captures[0].Status, captures[1].Status, captures[2].Status,
            captures[0].NewCommits!.Length, captures[1].NewCommits!.Length, captures[2].NewCommits!.Length, git.Invocations.Count, retainedPath);
        output.WriteLine("Scanner events per operation: {0}. Rejected preview bytes per operation: {1}. Logger calibrations outside operations: {2}.",
            string.Join(",", boundaries.Select(row => row.ScannerEvents!.Length)),
            string.Join(",", boundaries.Select(row => row.PreviewOffsetAfter - row.PreviewOffsetBefore)), calibration.Length);

        /// <summary>Invokes one fixture preview, then reads real Git state independently of its returned status.</summary>
        async Task<Phase0GitPreviewCapture> RunAndObserve(string operation, bool includeProtectedCandidate)
        {
            var beforeHead = (await git.Run("rev-parse", "HEAD")).Trim();
            var indexPath = Path.Combine(repository, ".git", "index");
            var beforeIndex = HashFile(indexPath);
            var firstMutation = git.Invocations.Count;
            var scannerStart = scanner.Events.Count;
            var scannerEnabled = scannerLogger.IsEnabled(LogLevel.Warning);
            var previewStart = previewReader.Position;
            var previewConnected = previewReader.CanRead && !previewReader.SafeFileHandle.IsClosed;
            var status = await Preview(reference, includeProtectedCandidate);
            var scannerEnd = scanner.Events.Count;
            var scannerEvents = scanner.Events.Skip(scannerStart).Take(scannerEnd - scannerStart)
                .Select(entry => JsonSerializer.Serialize(entry)).ToArray();
            using var previewBytes = new MemoryStream();
            await previewReader.CopyToAsync(previewBytes, token);
            var preview = Utf8.GetString(previewBytes.ToArray());
            boundaries.Add(new(operation, status, scannerEnabled, scannerStart, scannerEnd, scannerEvents,
                previewConnected && previewReader.CanRead && !previewReader.SafeFileHandle.IsClosed,
                previewStart, previewReader.Position, preview));
            var mutationCommands = git.Invocations.Skip(firstMutation).Select(invocation => invocation.Command).ToArray();

            var afterHead = (await git.Run("rev-parse", "HEAD")).Trim();
            var indexEntries = await git.Run("ls-files", "--stage", "-z");
            var staged = new List<Phase0GitStagedBlob>();
            foreach (var entry in ReadRecords(indexEntries))
                staged.Add(new(entry, await git.Run("cat-file", "blob", ReadObjectId(entry, 1))));

            var newHistory = new List<Phase0GitNewCommit>();
            var revList = await git.Run("rev-list", $"{beforeHead}..{afterHead}");
            foreach (var commit in revList.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var commitObject = await git.Run("cat-file", "commit", commit);
                var tree = await git.Run("ls-tree", "-rtz", commit);
                var entries = ReadRecords(tree);
                Assert.True(entries.Count == 1, "The owned Git tree must contain exactly one entry.");
                var blob = await git.Run("cat-file", "blob", ReadObjectId(entries[0], 2));
                newHistory.Add(new(commit, commitObject, tree, blob));
            }

            var gitStatus = await git.Run("status", "--porcelain=v1", "-z", "--untracked-files=all");
            return new(operation, status, beforeHead, afterHead, await File.ReadAllTextAsync(payloadPath, Utf8, token),
                gitStatus, beforeIndex, HashFile(indexPath), staged.ToArray(), newHistory.ToArray(), mutationCommands,
                preview.Length == 0 ? null : preview);
        }

        /// <summary>Runs the selected sanitizer before any write or native staging of the candidate.</summary>
        async Task<int> Preview(string opaqueReference, bool includeProtectedCandidate)
        {
            var resolved = protectedValues[opaqueReference];
            loads++;
            var candidate = includeProtectedCandidate ? ApprovedPayload + "Authorization: Bearer " + resolved : ApprovedPayload;
            var safe = sanitizer.SanitizeString(candidate);
            Assert.NotNull(safe);
            Assert.False(safe.Contains(resolved, StringComparison.Ordinal), "The selected detector exposed the protected fixture.");
            if (!string.Equals(candidate, safe, StringComparison.Ordinal))
            {
                var response = JsonSerializer.Serialize(new { status = 422, code = "secret_detected" });
                await using var writer = new FileStream(previewPath, FileMode.Append, FileAccess.Write,
                    FileShare.ReadWrite, bufferSize: 4096, useAsync: true);
                await writer.WriteAsync(Utf8.GetBytes(response), token);
                return 422;
            }

            if (!string.Equals(await File.ReadAllTextAsync(payloadPath, Utf8, token), candidate, StringComparison.Ordinal))
            {
                await File.WriteAllTextAsync(payloadPath, candidate, Utf8, token);
                await git.Run("add", "--", PayloadFile);
                await git.Run("commit", "--quiet", "-m", "Publish disposable preview fixture");
            }
            return 200;
        }
    }

    /// <summary>Splits Git's NUL-delimited observation while retaining the delimiters and exact entry text.</summary>
    private static IReadOnlyList<string> ReadRecords(string value)
    {
        Assert.True(value.Length == 0 || value[^1] == '\0', "Git did not complete its NUL-delimited observation.");
        var entries = value.Split('\0');
        Assert.True(entries.Take(entries.Length - 1).All(entry => entry.Length > 0), "Git returned an empty entry.");
        return entries.Take(entries.Length - 1).Select(entry => entry + "\0").ToArray();
    }

    /// <summary>Extracts one Git object identifier without passing arbitrary metadata to the native child.</summary>
    private static string ReadObjectId(string entry, int ordinal)
    {
        var columns = entry.Split(' ', 3);
        Assert.True(columns.Length == 3, "The Git observation did not have the required object columns.");
        var id = columns[ordinal];
        if (ordinal == 2)
            id = id.Split('\t', 2)[0];
        Assert.True(Regex.IsMatch(id, @"\A[0-9a-f]{40}\z"), "A Git object identifier was malformed.");
        return id;
    }

    /// <summary>Hashes exact file bytes, including the binary staging index, without logging content.</summary>
    private static string HashFile(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    /// <summary>Captures normal events through the selected scanner's real logger interface.</summary>
    /// <remarks>2026-11-26: TASK-FEDPH0-007 B12, FR-MCP-184 ac-ReceiptsAndLogsContainNoCredentials,
    /// TR-MCP-FEDERATION-011 and TEST-MCP-232. Calibration is performed outside the observation windows.</remarks>
    private sealed class ScannerLogObserver : ILogger<SessionLogSanitizer>
    {
        /// <summary>Captured logger messages with their structured state, in observed order.</summary>
        internal List<ScannerEvent> Events { get; } = [];

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;
            var fields = state is IEnumerable<KeyValuePair<string, object?>> structured
                ? structured.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value?.ToString())).ToArray()
                : [];
            Events.Add(new(logLevel.ToString(), eventId.Id, eventId.Name, formatter(state, exception), fields, exception?.ToString()));
        }
    }

    /// <summary>Retains formatted and structured scanner output for bounded canary checks.</summary>
    private sealed record ScannerEvent(string Level, int EventId, string? EventName, string Message,
        KeyValuePair<string, string?>[] Fields, string? Exception);

    /// <summary>Retains independently observed synchronous native process identity and outcome.</summary>
    private sealed record Invocation(string Command, int Pid, int ExitCode);

    /// <summary>Executes Git with explicit empty config/template, no hooks and no ambient repository overrides.</summary>
    private sealed class FixtureGit(string executable, string repository, string template, string config, CancellationToken token)
    {
        /// <summary>Completed child processes in launch order.</summary>
        internal List<Invocation> Invocations { get; } = [];

        /// <summary>Runs one native Git command and captures complete strict UTF-8 stdout, preserving NUL separators.</summary>
        internal async Task<string> Run(params string[] arguments)
        {
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = repository,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8
            };
            foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(name);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = config;
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            foreach (var argument in new[]
                     { "-c", $"core.hooksPath={template}", "-c", "core.autocrlf=false", "-c", "commit.gpgSign=false",
                       "-c", "user.name=Phase 0 Fixture", "-c", "user.email=fixture@example.invalid" }.Concat(arguments))
                start.ArgumentList.Add(argument);
            using var process = new Process { StartInfo = start };
            Assert.True(process.Start(), "Git child did not start.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                var value = await stdout;
                await stderr;
                Invocations.Add(new(arguments[0], process.Id, process.ExitCode));
                Assert.True(process.ExitCode == 0, $"Git operation {arguments[0]} failed ({process.ExitCode}).");
                return value;
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
                throw;
            }
        }
    }
}
