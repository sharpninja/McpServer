using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Measures the six supported credential-output channels of the owned Windows publication route.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B12, FR-MCP-184 ac-ReceiptsAndLogsContainNoCredentials,
/// TR-MCP-FEDERATION-011, TEST-MCP-232. The partial capture leaves the full paired-host assertion intact.
/// 2026-12-04: FR-MCP-184 ac-ReceiptsAndLogsContainNoCredentials, TR-MCP-FEDERATION-011 and TEST-MCP-232.
/// Runs the original command, retry, and failure checks with the same guarded publisher and Linux native child.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsProtectedCaptureTests(ITestOutputHelper output)
{
    /// <summary>Uses the prior guarded operation, exact retry and conflicting retry without leaking the stdin fixture.</summary>
    [Fact]
    public void ProtectedPublicationCommandRetryAndFailureKeepSixObservedChannelsClean()
    {
        var capture = new ProtectedPublicationCapture(output);
        capture.Run();
    }

    /// <summary>Runs the existing publisher and its unchanged HTTP/2 client with disposable native stores.</summary>
    private sealed class ProtectedPublicationCapture
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private readonly string root;
        private readonly string publication;
        private readonly string repo;
        private readonly string config;
        private readonly string app;
        private readonly string dolt;
        private readonly string dotnet = Require("QBRAIN_PHASE0_TASK007_CAPTURE_DOTNET");
        private readonly string donor = Require("QBRAIN_PHASE0_TASK007_CAPTURE_PUBLISHER");
        private readonly string protectedReference = Guid.NewGuid().ToString("N");
        private readonly string canary = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        private readonly Guid project = Guid.NewGuid();
        private readonly Guid node = Guid.NewGuid();
        private readonly Guid request = Guid.NewGuid();
        private readonly List<object> launches = [];
        private readonly List<object> completedStreams = [];
        private readonly List<object> endpoints = [];
        private readonly ITestOutputHelper output;

        /// <summary>Allocates a distinct run root and fixes all store and executable paths.</summary>
        internal ProtectedPublicationCapture(ITestOutputHelper output)
        {
            this.output = output;
            root = Path.Combine(Require("QBRAIN_PHASE0_TASK007_CAPTURE_ROOT"), Guid.NewGuid().ToString("N"));
            publication = Path.Combine(root, "publication");
            repo = Path.Combine(publication, "public");
            config = Path.Combine(publication, "config");
            var projectDirectory = OperatingSystem.IsLinux() ? "app/src/publisher" : "app";
            app = Path.Combine(root, projectDirectory, "bin", "Release", "net10.0", "PublicationFixture.dll");
            dolt = Require("QBRAIN_PHASE0_TASK007_CAPTURE_DOLT");
            var expectedDoltHash = OperatingSystem.IsWindows()
                ? "A14186182672279AAA5DF8E88ADFCCB56922A74B7BF1FFD40CB411D306E59820"
                : "17A1414D6887B6691E0D16CF344119FCEE47E050C961073BD1572101D0A75834";
            Assert.Equal(expectedDoltHash, Hash(File.ReadAllBytes(dolt)));
            Directory.CreateDirectory(root);
            output.WriteLine("B12 owned protected capture root {0}", root);
        }

        /// <summary>Executes the exact 200/200/409 sequence and validates the same tested capture assertion.</summary>
        internal void Run()
        {
            PreparePublisher();
            var (baseline, candidate) = PrepareStore();
            var captures = new Dictionary<string, IReadOnlyDictionary<string, string?>>(StringComparer.Ordinal);
            var command = Capture("command", candidate, baseline, protectedReference);
            Assert.Equal(200, command.Status);
            Assert.Equal((request, candidate, 8L), (command.Body.GetProperty("requestId").GetGuid(),
                command.Body.GetProperty("publishedHead").GetString(), command.Body.GetProperty("publishedGeneration").GetInt64()));
            Assert.Equal((baseline, candidate), (command.Before, command.After));
            captures.Add("command", command.Channels);

            var retry = Capture("retry", candidate, baseline, protectedReference);
            Assert.Equal(200, retry.Status);
            Assert.Equal(command.Body.GetRawText(), retry.Body.GetRawText());
            Assert.Equal(command.Ledger, retry.Ledger);
            Assert.Equal((candidate, candidate), (retry.Before, retry.After));
            captures.Add("retry", retry.Channels);

            var failure = Capture("failure", baseline, baseline, protectedReference);
            Assert.Equal(409, failure.Status);
            Assert.Equal("request_id_conflict", failure.Body.GetProperty("code").GetString());
            Assert.Equal(command.Ledger, failure.Ledger);
            Assert.Equal((candidate, candidate), (failure.Before, failure.After));
            captures.Add("failure", failure.Channels);

            Phase0WindowsProtectedPublicationCaptureContract.AssertCaptured(captures, protectedReference, canary);
            var safeCapture = new
            {
                observations = captures, endpoints,
                operations = new[] { "command", "retry", "failure" },
                coveredChannels = captures["command"].Keys,
                host = Environment.MachineName, hostCovered = captures.Values.Sum(channels => channels.Count),
                hostDenominator = 39, bothHostsDenominator = 78,
                executableSha256 = Hash(File.ReadAllBytes(dolt)), publisherAssemblySha256 = Hash(File.ReadAllBytes(app))
            };
            File.WriteAllText(Path.Combine(root, "protected-publication-capture.json"), Checked(JsonSerializer.Serialize(safeCapture, Json)));
        }

        /// <summary>Copies exact B11 fixture sources and adds observers only around nested native process launches.</summary>
        private void PreparePublisher()
        {
            var buildRoot = Path.Combine(root, "app");
            var path = Directory.CreateDirectory(OperatingSystem.IsLinux() ? Path.Combine(buildRoot, "src/publisher") : buildRoot).FullName;
            const string ProgramHash = "53B97FF9C0C79B78B95909FA9CF84482F00FB62DA9F4CFA7C5B1F87B9A4F18AB";
            var source = PinnedBytes(donor, "Program.cs", ProgramHash);
            var text = Encoding.UTF8.GetString(source);
            text = Bind(text, "        using var process = Process.Start(start)", """
                    var invocation = JsonSerializer.Serialize(new { kind = "argv", start.FileName, arguments = start.ArgumentList.ToArray() });
                    AssertPublicCapture(invocation);
                    var launchTrace = Path.Combine(root, "observed-native-children.jsonl");
                    File.AppendAllText(launchTrace, invocation + Environment.NewLine);
                    using var process = Process.Start(start)
            """);
            text = Bind(text, "        var diagnostic = await error;", """
                    var diagnostic = await error;
                    var observation = await output;
                    AssertPublicCapture(diagnostic);
                    AssertPublicCapture(observation);
                    File.AppendAllText(launchTrace, JsonSerializer.Serialize(new
                    {
                        kind = "exit", pid = process.Id, process.ExitCode, stdout = observation, stderr = diagnostic
                    }) + Environment.NewLine);
            """);
            text = Bind(text, "        return await output;", "        return observation;");
            text = Bind(text, "    private async Task<string> RunAsync(params string[] arguments)", """
                /// <summary>Refuses to emit an observed private fixture value into diagnostics or generated files.</summary>
                private void AssertPublicCapture(string value)
                {
                    if (value.Contains(authorization, StringComparison.Ordinal))
                        throw new InvalidOperationException("Protected fixture value was observed at a native child boundary.");
                }

                private async Task<string> RunAsync(params string[] arguments)
            """);
            if (OperatingSystem.IsLinux())
            {
                text = Bind(text, """        start.Environment["PATH"] = "C:/msys64/mingw64/bin;" + start.Environment["PATH"];""",
                    "        // The Linux fixture launches the pinned Dolt executable by absolute path.");
            }

            File.WriteAllText(Path.Combine(path, "Program.cs"), text);
            if (OperatingSystem.IsLinux())
            {
                CopyPinned("PublicationFixture.csproj", "954CCDCFA3486D1C87C4730AA546673F5597CCD573A7736372E870A14247640C");
                CopyPinned("PublicationObserver.cs", "D111BFB99DFCAAB35FA2C7DD2E6D30D046BE7D037D8D0A784580FD981CD8D083");
                CopyPinned(".editorconfig", "6C3E3C2DC871443D928B1C8626E1647652C421B2AA5E63E1F864F247868CB914");
                Directory.CreateDirectory(Path.Combine(buildRoot, "tests"));
                File.Copy(Path.Combine(donor, "GitVersion.yml"), Path.Combine(buildRoot, "GitVersion.yml"));
                var solution = Path.Combine(buildRoot, "ProtectedCapture.slnx");
                File.WriteAllText(solution, """<Solution><Project Path="src/publisher/PublicationFixture.csproj" /></Solution>""");
                RunProcess(dotnet, buildRoot, [Require("QBRAIN_PHASE0_TASK007_CAPTURE_NUKE"), "Compile", "--root", buildRoot,
                    "--solution", solution, "--configuration", "Release"], waitSeconds: 150);
                return;
            }

            CopyPinned("PublicationFixture.csproj", "C13C555921DFD95701FFBA874E2CC4BC9D7F5DD14C7B4AD314C622A5F103320A");
            CopyPinned("PublicationObserver.cs", "D111BFB99DFCAAB35FA2C7DD2E6D30D046BE7D037D8D0A784580FD981CD8D083");
            Directory.CreateDirectory(Path.Combine(path, "lib"));
            CopyPinned("lib/Microsoft.Data.Sqlite.dll", "1DFBF0E7BC0ACE8F9D411ABDBC64362D5225BDF53AD68444B792AF35AC611E29");
            CopyPinned("lib/SQLitePCLRaw.batteries_v2.dll", "94AC800C6B93AE50A025F247547781DEBE18391110667C5E242F51D8AC188FFB");
            CopyPinned("lib/SQLitePCLRaw.core.dll", "3D2ED8E186F124F988EBDB45D0354185B424357BE2433BBA0033AB9EC31BD25B");
            CopyPinned("lib/SQLitePCLRaw.provider.e_sqlite3.dll", "232990C8372AFF30574EEF9CC280B486EE6F39F8A66F83EA495DD0DBAE98740C");
            CopyPinned("lib/e_sqlite3.dll", "B7385D722C83FB52142A00477A726723745916D22A555711EE89834C1111FB2E");
            RunProcess(dotnet, path, ["build", "PublicationFixture.csproj", "--configuration", "Release", "--nologo",
                "-p:UseArtifactsOutput=false"], waitSeconds: 150);

            void CopyPinned(string name, string hash) => File.WriteAllBytes(Path.Combine(path, name), PinnedBytes(donor, name, hash));
        }

        /// <summary>Creates a minimal same-schema native candidate and owned public ref with an exact parent.</summary>
        private (string Baseline, string Candidate) PrepareStore()
        {
            Directory.CreateDirectory(repo);
            var configDir = Directory.CreateDirectory(Path.Combine(config, ".dolt")).FullName;
            File.WriteAllText(Path.Combine(configDir, "config_global.json"),
                JsonSerializer.Serialize(new Dictionary<string, string> { ["metrics.disabled"] = "true" }));
            File.WriteAllText(Path.Combine(publication, "seed.json"),
                JsonSerializer.Serialize(new { nodeId = node, projectId = project, hubEpoch = 3, targetBranch = "main" }, Json));
            Dolt(repo, "init", "--name", "Protected Capture Fixture", "--email", "b12@example.invalid");
            Dolt(repo, "config", "--local", "--add", "user.name", "B12 Fixture");
            Dolt(repo, "config", "--local", "--add", "user.email", "b12@example.invalid");
            AddFixture(repo, "CREATE TABLE fixture (id INT PRIMARY KEY, val VARCHAR(32) NOT NULL);" +
                " INSERT INTO fixture VALUES (1,'base'),(2,'branch'),(3,'main');", "B12 baseline");
            var baseline = Head(repo);
            var source = Path.Combine(root, "candidate-source");
            CopyRepository(repo, source);
            AddFixture(source, "UPDATE fixture SET val='published' WHERE id=1", "B12 protected publication candidate");
            var candidate = Head(source);
            Assert.NotEqual(baseline, candidate);
            Assert.Equal(baseline, Scalar(source, $"SELECT parent_hash FROM dolt_commit_ancestors AS OF '{candidate}' WHERE commit_hash='{candidate}'"));
            var uploadStore = Path.Combine(source, ".dolt", "noms");
            var upload = OperatingSystem.IsWindows() ? new Uri(uploadStore) : new UriBuilder(Uri.UriSchemeFile, "", -1, uploadStore).Uri;
            Dolt(repo, "remote", "add", "candidate-upload", upload.AbsoluteUri);
            return (baseline, candidate);
        }

        /// <summary>Collects independently observed channels for one authorized HTTP/2 operation.</summary>
        private Attempt Capture(string operation, string candidate, string expected, string reference)
        {
            launches.Clear();
            completedStreams.Clear();
            var before = Head(repo);
            var historyBefore = ReadCommitIds();
            var filesBefore = SnapshotFiles();
            var launchFile = Path.Combine(publication, "observed-native-children.jsonl");
            var traceBefore = File.Exists(launchFile) ? Checked(File.ReadAllText(launchFile)) : "";
            var body = JsonSerializer.Serialize(new
            {
                requestId = request, projectId = project, branch = "main", hubEpoch = 3,
                candidateHead = candidate, expectedPublishedHead = expected
            }, Json);
            var (transport, serverLog) = Request(body, operation, reference);
            var parsed = Parse(transport.Stdout);
            Assert.Equal("2.0", parsed.GetProperty("version").GetString());
            var ledger = RunProcess(dotnet, publication, [app, "read", publication]);
            var durable = Parse(ledger.Stdout);
            Assert.Equal(8, durable.GetProperty("generation").GetInt64());
            var intent = Assert.Single(durable.GetProperty("intents").EnumerateArray());
            Assert.Equal("Completed", intent.GetProperty("state").GetString());
            Assert.Equal(request.ToString(), intent.GetProperty("requestId").GetString());
            Assert.Equal(node.ToString(), intent.GetProperty("nodeId").GetString());
            Assert.Equal(project.ToString(), intent.GetProperty("projectId").GetString());
            var after = Head(repo);
            var historyAfter = ReadCommitIds();
            var addedIds = historyAfter.Except(historyBefore, StringComparer.Ordinal).ToArray();
            if (operation == "command")
                Assert.Equal(candidate, Assert.Single(addedIds));
            else
                Assert.Empty(addedIds);
            var added = addedIds.Select(hash => Dolt(repo, "sql", "-r", "csv", "-q",
                $"SELECT * FROM dolt_log WHERE commit_hash='{hash}'")).ToArray();
            var delta = Dolt(repo, "diff", before, after);
            var working = new
            {
                rows = Dolt(repo, "sql", "-r", "csv", "-q", "SELECT * FROM fixture ORDER BY id"),
                status = Dolt(repo, "status"),
                diff = Dolt(repo, "diff")
            };
            Assert.Contains("1,published", working.rows);
            Assert.Empty(working.diff.Trim());
            var allTrace = Checked(File.ReadAllText(launchFile));
            Assert.True(allTrace.StartsWith(traceBefore, StringComparison.Ordinal), "The observed child launch record did not append.");
            var childRecords = allTrace[traceBefore.Length..].Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(Parse).ToArray();
            var childArgs = childRecords.Where(item => item.GetProperty("kind").GetString() == "argv").ToArray();
            var childOutputs = childRecords.Where(item => item.GetProperty("kind").GetString() == "exit").ToArray();
            Assert.Equal(childArgs.Length, childOutputs.Length);
            if (operation == "command")
                Assert.Contains(childArgs, item => item.GetProperty("arguments")[0].GetString() == "merge");
            else
                Assert.All(childArgs, item => Assert.Equal("sql", item.GetProperty("arguments")[0].GetString()));
            var filesAfter = SnapshotFiles();
            var newBytes = filesAfter.Where(file => !filesBefore.TryGetValue(file.Key, out var previous) || previous != file.Value)
                .ToDictionary(StringComparer.Ordinal);
            Assert.Contains(newBytes, file => file.Key.StartsWith("publication-ca-", StringComparison.Ordinal));

            return new(parsed.GetProperty("status").GetInt32(), parsed.GetProperty("reply"), ledger.Stdout, before, after,
                new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["argv"] = Checked(JsonSerializer.Serialize(new { launcher = launches.ToArray(), publisherChildren = childArgs }, Json)),
                    ["receipts"] = Checked(JsonSerializer.Serialize(new { transportReply = parsed, durableReceipt = durable }, Json)),
                    ["logs"] = Checked(JsonSerializer.Serialize(new { serverLog, wrappedChildren = completedStreams.ToArray(), publisherChildren = childOutputs }, Json)),
                    ["generated_files"] = Checked(JsonSerializer.Serialize(newBytes, Json)),
                    ["dolt_working_sets"] = Checked(JsonSerializer.Serialize(working, Json)),
                    ["dolt_new_history"] = Checked(JsonSerializer.Serialize(new { before, after, added, delta }, Json))
                });
        }

        /// <summary>Starts, uses and stops one owned publisher on the same durable root.</summary>
        private (Streams Client, Streams Server) Request(string body, string operation, string reference)
        {
            Assert.True(string.Equals(reference, protectedReference, StringComparison.Ordinal), "Could not resolve the fixture reference.");
            var privateInput = canary;
            using var server = Launch(dotnet, publication, [app, publication, dolt, "None"]);
            var stderr = server.StandardError.ReadToEndAsync();
            string startup = "";
            Task<string>? remainder = null;
            Streams? client = null;
            try
            {
                server.StandardInput.WriteLine(privateInput);
                server.StandardInput.Flush();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                startup = Checked(server.StandardOutput.ReadLineAsync(timeout.Token).AsTask().GetAwaiter().GetResult() ?? "");
                remainder = server.StandardOutput.ReadToEndAsync();
                var ready = Parse(startup);
                var origin = ready.GetProperty("origin").GetString()!;
                var address = new Uri(origin);
                Assert.Equal(("https", "127.0.0.1", "/"), (address.Scheme, address.Host, address.AbsolutePath));
                Assert.Equal(server.Id, ready.GetProperty("pid").GetInt32());
                var ca = ready.GetProperty("caPath").GetString()!;
                Assert.Equal(Path.GetFullPath(publication), Path.GetDirectoryName(Path.GetFullPath(ca)));
                endpoints.Add(new { operation, server.Id, address.Port });
                client = RunProcess(dotnet, publication, [app, "request", origin, ca, ready.GetProperty("pin").GetString()!], [privateInput, body]);
            }
            finally
            {
                server.StandardInput.Close();
                if (!server.WaitForExit(5000))
                {
                    server.Kill(entireProcessTree: true);
                    Assert.True(server.WaitForExit(5000), "Owned capture publisher did not exit.");
                }
            }
            Assert.Equal(0, server.ExitCode);
            return (client!, new(Checked(startup + Environment.NewLine + remainder!.GetAwaiter().GetResult()),
                Checked(stderr.GetAwaiter().GetResult())));
        }

        /// <summary>Scans bytes of files in the owned publication root before retaining path, length and hash.</summary>
        private Dictionary<string, string> SnapshotFiles()
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var utf8 = Encoding.UTF8.GetBytes(canary);
            var utf16 = Encoding.Unicode.GetBytes(canary);
            foreach (var file in Directory.EnumerateFiles(publication, "*", SearchOption.AllDirectories))
            {
                var bytes = File.ReadAllBytes(file);
                Assert.True(bytes.AsSpan().IndexOf(utf8) < 0 && bytes.AsSpan().IndexOf(utf16) < 0,
                    "The protected fixture value appeared in generated file bytes.");
                files.Add(Checked(Path.GetRelativePath(publication, file)), $"{bytes.Length}:{Hash(bytes)}");
            }
            return files;
        }

        /// <summary>Reads immutable visible commit IDs without mistaking a changed refs annotation for new history.</summary>
        private string[] ReadCommitIds()
        {
            var ids = Dolt(repo, "sql", "-r", "csv", "-q", "SELECT commit_hash FROM dolt_log ORDER BY commit_hash")
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
            Assert.All(ids, id => Assert.Matches("^[0-9a-v]{32}$", id));
            return ids;
        }

        /// <summary>Uses the physical native head of a named disposable repository.</summary>
        private string Head(string repo)
        {
            var value = Scalar(repo, "SELECT DOLT_HASHOF('HEAD') AS hash");
            Assert.Matches("^[0-9a-v]{32}$", value);
            return value;
        }

        /// <summary>Returns the sole measured SQL value in the native result.</summary>
        private string Scalar(string repo, string sql) => Assert.Single(Dolt(repo, "sql", "-r", "csv", "-q", sql)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1));

        /// <summary>Applies and commits a named fixture change without any protected input.</summary>
        private void AddFixture(string repo, string sql, string name)
        {
            Dolt(repo, "sql", "-q", sql);
            Dolt(repo, "add", "fixture");
            Dolt(repo, "commit", "-m", name);
        }

        /// <summary>Runs a native command, keeping actual stderr inside the observed process boundary.</summary>
        private string Dolt(string repo, params string[] arguments) => RunProcess(dolt, repo, arguments).Stdout;

        /// <summary>Captures actual child stdout/stderr and sends any private input only through redirected stdin.</summary>
        private Streams RunProcess(string executable, string directory, string[] arguments, string[]? input = null, int waitSeconds = 60)
        {
            using var child = Launch(executable, directory, arguments);
            var stdout = child.StandardOutput.ReadToEndAsync();
            var stderr = child.StandardError.ReadToEndAsync();
            if (input is not null)
                foreach (var line in input) child.StandardInput.WriteLine(line);
            child.StandardInput.Close();
            if (!child.WaitForExit(waitSeconds * 1000))
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit();
                Assert.Fail("An owned protected-capture child timed out.");
            }
            var result = new Streams(Checked(stdout.GetAwaiter().GetResult()), Checked(stderr.GetAwaiter().GetResult()));
            Assert.True(child.ExitCode == 0, $"Owned {Path.GetFileName(executable)} failed with {child.ExitCode}. {result.Stderr}{Environment.NewLine}{result.Stdout}");
            completedStreams.Add(new { child.Id, child.ExitCode, result.Stdout, result.Stderr });
            return result;
        }

        /// <summary>Starts a child inside the owned environment and records its actual submitted argument list.</summary>
        private Process Launch(string executable, string directory, string[] arguments)
        {
            var info = new ProcessStartInfo(executable)
            {
                WorkingDirectory = directory, CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in arguments) info.ArgumentList.Add(Checked(arg));
            foreach (var name in info.Environment.Keys.Where(key => key.StartsWith("DOLT_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("QBRAIN_PHASE0_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(name);
            if (OperatingSystem.IsWindows())
                info.Environment["PATH"] = "C:/msys64/mingw64/bin;" + info.Environment["PATH"];
            if (OperatingSystem.IsLinux() && arguments.Length > 1 && arguments[1] == "Compile")
            {
                // Keep the disposable Nuke project's binary and intermediate output under its own root.
                info.Environment.Remove("ArtifactsPath");
                info.Environment.Remove("UseArtifactsOutput");
            }
            info.Environment["DOLT_ROOT_PATH"] = config.Replace('\\', '/');
            info.Environment["DOLT_DISABLE_VERSION_CHECKS"] = "true";
            info.Environment["DOLT_DISABLE_EVENT_FLUSH"] = "true";
            info.Environment["DOLT_DISABLE_CHUNK_JOURNAL"] = "true";
            info.Environment["TEMP"] = root;
            info.Environment["TMP"] = root;
            var process = Process.Start(info)!;
            launches.Add(new { process.Id, info.FileName, arguments = info.ArgumentList.ToArray() });
            return process;
        }

        /// <summary>Checks unredacted text before any display or durable fixture write.</summary>
        private string Checked(string text)
        {
            Assert.False(text.Contains(canary, StringComparison.Ordinal), "The fixture value appeared in an owned process or capture.");
            return text;
        }

        /// <summary>Reads a known safe fixture source only when its byte-level pin matches.</summary>
        private static byte[] PinnedBytes(string root, string name, string expected)
        {
            var bytes = File.ReadAllBytes(Path.Combine(root, name));
            Assert.Equal(expected, Hash(bytes));
            return bytes;
        }

        /// <summary>Places a capture observer at one unique pinned source point.</summary>
        private static string Bind(string text, string anchor, string replacement)
        {
            var at = text.IndexOf(anchor, StringComparison.Ordinal);
            Assert.True(at >= 0 && text.IndexOf(anchor, at + anchor.Length, StringComparison.Ordinal) < 0,
                "Pinned fixture observation point was missing or ambiguous.");
            return text.Remove(at, anchor.Length).Insert(at, replacement);
        }

        /// <summary>Reads a copy of an actual subprocess JSON record.</summary>
        private static JsonElement Parse(string text)
        {
            using var data = JsonDocument.Parse(text);
            return data.RootElement.Clone();
        }

        /// <summary>Copies the committed source into an independent repository, preserving the original.</summary>
        private static void CopyRepository(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)));
            Assert.Equal(Hash(File.ReadAllBytes(Path.Combine(source, ".dolt/noms/manifest"))),
                Hash(File.ReadAllBytes(Path.Combine(target, ".dolt/noms/manifest"))));
        }

        /// <summary>Returns a named Nuke-owned invocation input.</summary>
        private static string Require(string name) => Environment.GetEnvironmentVariable(name)
            ?? throw new InvalidOperationException($"Missing owned protected-capture input {name}.");

        /// <summary>Hashes actual observed bytes for a retained nonsecret receipt.</summary>
        private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

        /// <summary>Captures actual child streams after a successful private operation.</summary>
        private sealed record Streams(string Stdout, string Stderr);

        /// <summary>Collects independent state and response measurements used for one operation assertion.</summary>
        private sealed record Attempt(int Status, JsonElement Body, string Ledger, string Before, string After,
            IReadOnlyDictionary<string, string?> Channels);
    }
}
