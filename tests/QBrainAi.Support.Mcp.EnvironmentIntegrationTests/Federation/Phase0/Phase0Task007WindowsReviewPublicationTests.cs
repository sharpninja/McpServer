using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Exercises the original B11 review assertion against two scoped disposable native publishers.</summary>
/// <remarks>
/// 2026-11-26: TASK-FEDPH0-007 B11, FR-MCP-180 ac-UnrelatedPublicationContinues,
/// TR-MCP-FEDERATION-007 and TEST-MCP-228. Reads actual local and public refs after each
/// guarded TLS publication and reopens the same durable state on Windows.
/// 2026-12-04: FR-MCP-180 ac-UnrelatedPublicationContinues, TR-MCP-FEDERATION-007 and TEST-MCP-228.
/// Runs the same two isolated review routes with the pinned Linux staging and publication fixtures.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsReviewPublicationTests(ITestOutputHelper output)
{
    /// <summary>Preserves a blocked Atlas/main review across exact unrelated publications and restart.</summary>
    [Fact]
    public void UnrelatedPublicationsLeaveBlockedReviewIntact()
    {
        using var fixture = new ReviewRouteProbe(output);
        Phase0ReviewOperationsContract.AssertUnrelatedPublication(fixture);
    }

    /// <summary>Collects independently observed refs and SQLite state for the shared review contract.</summary>
    private sealed class ReviewRouteProbe : IPhase0ReviewOperationsProbe, IDisposable
    {
        private static readonly Guid ReviewId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private const string DonorDoltHash = "A14186182672279AAA5DF8E88ADFCCB56922A74B7BF1FFD40CB411D306E59820";
        private const string HelperHash = "65CC9BD606C7DE06854B25ABF8C978B7AD077EA31FC11F91192D56FA778C2A72";
        private readonly Route atlas;
        private readonly Route other;
        private readonly ITestOutputHelper output;
        private readonly string root;
        private readonly string publisher;
        private readonly string local;
        private readonly string config;
        private readonly string review;
        private readonly string dolt;
        private readonly string dotnet = Require("QBRAIN_PHASE0_TASK007_REVIEW_DOTNET");
        private readonly string pwsh = Require("QBRAIN_PHASE0_TASK007_REVIEW_PWSH");
        private readonly Dictionary<string, string> labels = new(StringComparer.Ordinal);
        private readonly List<object> observations = [];

        /// <summary>Allocates one fresh scratch root and derives fixed project/branch targets.</summary>
        public ReviewRouteProbe(ITestOutputHelper output)
        {
            this.output = output;
            root = Path.Combine(Require("QBRAIN_PHASE0_TASK007_REVIEW_ROOT"), Guid.NewGuid().ToString("N"));
            var source = Require("QBRAIN_PHASE0_TASK007_REVIEW_TASK003");
            dolt = Path.Combine(source, OperatingSystem.IsWindows()
                ? "dolt-task003-windows-amd64-r2.exe" : "dolt-task003-linux-amd64");
            var publisherRoot = OperatingSystem.IsWindows() ? Path.Combine(root, "review-runtimes") : Require("QBRAIN_PHASE0_TASK007_REVIEW_RUNTIME");
            publisher = Path.Combine(publisherRoot, "publisher/bin/Release/net10.0/PublicationFixture.dll");
            local = Path.Combine(root, "atlas-local");
            config = Path.Combine(root, "config");
            review = Path.Combine(root, "review.sqlite");
            atlas = new(Path.Combine(root, "atlas"), "Atlas", "feature", Guid.Parse("10000000-0000-0000-0000-000000000001"));
            other = new(Path.Combine(root, "other"), "Other", "main", Guid.Parse("20000000-0000-0000-0000-000000000001"));
            Assert.Equal(OperatingSystem.IsWindows() ? DonorDoltHash : "17A1414D6887B6691E0D16CF344119FCEE47E050C961073BD1572101D0A75834", Hash(dolt));
            Directory.CreateDirectory(root);
            output.WriteLine("B11 owned review scope: {0}", root);
        }

        /// <inheritdoc />
        public void Prepare()
        {
            var donor = Require("QBRAIN_PHASE0_TASK007_REVIEW_TASK003");
            var helper = Require("QBRAIN_PHASE0_TASK007_REVIEW_HELPER");
            Assert.Equal(OperatingSystem.IsWindows() ? HelperHash : "E3A065E1938786FF7C9D87A1AEC322BB2EFDFE834EBDC2105DC7868422F7B998", Hash(helper));
            if (OperatingSystem.IsWindows())
            {
                Run(pwsh, root, ["-NoProfile", "-NonInteractive", "-File", Bootstrap(),
                    "-Task003Runtime", donor, "-FixtureRoot", root, "-Dotnet", dotnet, "-Go",
                    Require("QBRAIN_PHASE0_TASK007_REVIEW_GO")], timeoutSeconds: 900);
            }
            else if (OperatingSystem.IsLinux())
            {
                var source = Path.Combine(Require("QBRAIN_PHASE0_TASK007_REVIEW_RUNTIME"), "upload");
                var target = Path.Combine(root, "review-runtimes/upload");
                CopyDirectory(Path.Combine(source, "gateway/bin"), Path.Combine(target, "gateway/bin"));
                foreach (var name in new[] { "owned-read-backend", "Invoke-Upload.ps1" })
                {
                    var original = Path.Combine(source, name);
                    var copy = Path.Combine(target, name);
                    File.Copy(original, copy);
                    File.SetUnixFileMode(copy, File.GetUnixFileMode(original));
                    Assert.Equal(Hash(original), Hash(copy));
                }
            }
            else
            {
                throw new PlatformNotSupportedException("The native review fixture requires Windows or Linux.");
            }
            Configure(config);
            Initialize(atlas.Public, "c0");
            var c0 = Head(atlas.Public, "main");
            CopyRepository(atlas.Public, local);
            Change(atlas.Public, "UPDATE fixture SET val='main' WHERE id=3", "A1");
            var a1 = Head(atlas.Public, "main");
            Change(local, "UPDATE fixture SET val='local' WHERE id=3", "B1");
            var b1 = Head(local, "main");
            Assert.Equal(c0, Parent(atlas.Public, a1));
            Assert.Equal(c0, Parent(local, b1));
            AddLabel(a1, "A1"); AddLabel(b1, "B1");
            Dolt(atlas.Public, "checkout", "-b", "feature");
            Change(atlas.Public, "UPDATE fixture SET val='feature-original' WHERE id=1", "F1");
            Initialize(other.Public, "main");
            PrepareCandidate(atlas, helper, "F1", "F2");
            PrepareCandidate(other, helper, "X0", "X1");
            PrepareReview();
            Start(atlas);
            Start(other);
            AssertRefusals();
        }

        /// <inheritdoc />
        public void AdvanceClock(long elapsedSeconds)
            => throw new NotSupportedException("This fixture exercises unrelated publication.");

        /// <inheritdoc />
        public Phase0ReviewVisibility? ReadVisibility()
            => throw new NotSupportedException("This fixture exercises unrelated publication.");

        /// <inheritdoc />
        public bool Publish(string project, string branch, string head)
        {
            var route = project == "Atlas" ? atlas : other;
            Assert.Equal((route.Project, route.Branch, labels[route.Candidate]), (project, branch, head));
            var request = Guid.NewGuid();
            var reply = Request(route, route.ProjectId, branch, request);
            Assert.Equal(200, reply.GetProperty("status").GetInt32());
            var receipt = reply.GetProperty("reply");
            Assert.Equal(request, receipt.GetProperty("requestId").GetGuid());
            Assert.Equal(route.Candidate, receipt.GetProperty("publishedHead").GetString());
            Assert.Equal(8, receipt.GetProperty("publishedGeneration").GetInt64());
            Assert.NotEqual(Guid.Empty, receipt.GetProperty("receiptId").GetGuid());
            AssertPublicationRecord(route, request);
            observations.Add(new { publication = route.Project, branch, reply });
            return true;
        }

        /// <inheritdoc />
        public void Restart()
        {
            var atlasState = ReadPublisher(atlas).GetRawText();
            var otherState = ReadPublisher(other).GetRawText();
            Stop(atlas);
            Stop(other);
            Start(atlas);
            Start(other);
            Assert.Equal(atlasState, ReadPublisher(atlas).GetRawText());
            Assert.Equal(otherState, ReadPublisher(other).GetRawText());
        }

        /// <inheritdoc />
        public Phase0ReviewPublicationState ReadPublicationState()
        {
            var localMain = Head(local, "main");
            var publicMain = Head(atlas.Public, "main");
            var publicFeature = Head(atlas.Public, "feature");
            var otherMain = Head(other.Public, "main");
            using var store = OpenReview(SqliteOpenMode.ReadOnly);
            using var command = Phase0Task004NativeStateStore.Command(store, "SELECT id,project,branch,state FROM review");
            using var row = command.ExecuteReader();
            Assert.True(row.Read());
            Assert.Equal("Atlas", row.GetString(1));
            Assert.Equal("main", row.GetString(2));
            var state = new Phase0ReviewPublicationState(labels[localMain],
                new Dictionary<string, string>
                {
                    ["Atlas/main"] = labels[publicMain], ["Atlas/feature"] = labels[publicFeature],
                    ["Other/main"] = labels[otherMain]
                }, Guid.Parse(row.GetString(0)), row.GetString(3));
            Assert.False(row.Read());
            observations.Add(new { localMain, publicMain, publicFeature, otherMain, review = state });
            return state;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            try { Stop(atlas); }
            finally
            {
                try { Stop(other); }
                finally { File.WriteAllText(Path.Combine(root, "review-route-observations.json"), JsonSerializer.Serialize(observations, Json)); }
            }
        }

        /// <summary>Independently seeds C0 or X0 and the same-schema publication fixture.</summary>
        private void Initialize(string repo, string value)
        {
            Directory.CreateDirectory(repo);
            Dolt(repo, "init", "--name", "B11 Fixture", "--email", "b11@example.invalid");
            Dolt(repo, "config", "--local", "--add", "user.name", "B11 Fixture");
            Dolt(repo, "config", "--local", "--add", "user.email", "b11@example.invalid");
            Change(repo, $"CREATE TABLE fixture (id INT PRIMARY KEY, val VARCHAR(32) NOT NULL); " +
                $"INSERT INTO fixture VALUES (1,'original'),(2,'branch'),(3,'{value}')", "initial fixture");
        }

        /// <summary>Stages a native candidate and independently binds its exact parent to the permitted branch.</summary>
        private void PrepareCandidate(Route route, string helper, string baseLabel, string candidateLabel)
        {
            route.Expected = Head(route.Public, route.Branch);
            AddLabel(route.Expected, baseLabel);
            var seed = Path.Combine(route.Root, "private-seed");
            CopyRepository(route.Public, seed);
            if (route.Branch == "feature")
            {
                // The private staging transport always uses main. Preserve both literal refs in the public repo.
                Dolt(seed, "branch", "-m", "main", "retained-public-main");
                Dolt(seed, "branch", "-m", "feature", "main");
                Dolt(seed, "checkout", "main");
            }
            Assert.Equal(route.Expected, Head(seed, "main"));
            Assert.Equal(route.Expected, Value(seed, "SELECT DOLT_HASHOF('HEAD') AS hash"));
            var upload = Path.Combine(root, "review-runtimes/upload");
            var receiptFile = Path.Combine(route.Root, "stage.json");
            Run(pwsh, root, ["-NoProfile", "-NonInteractive", "-File", Path.Combine(upload, "Invoke-Upload.ps1"),
                "-Runtime", upload, "-Dolt", dolt, "-Pwsh", pwsh, "-Helper", helper, "-Seed", seed,
                "-Dotnet", dotnet, "-Receipt", receiptFile, "-ProjectNamespace", route.Project.ToLowerInvariant()],
                timeoutSeconds: 120);
            var receipt = Parse(File.ReadAllText(receiptFile));
            Assert.True(receipt.GetProperty("passed").GetBoolean(), $"Native stage failed. Receipt {receiptFile}");
            Assert.True(receipt.GetProperty("allOwnedProcessesExited").GetBoolean());
            Assert.False(receipt.GetProperty("fixtureCredentialsDetectedInCapturedOutput").GetBoolean());
            var stage = receipt.GetProperty("observations");
            route.Candidate = stage.GetProperty("stagedHead").GetString()!;
            var stageRoot = receipt.GetProperty("run").GetString()!;
            Assert.Equal(stage.GetProperty("sourceHead").GetString(), route.Candidate);
            Assert.Equal(route.Expected, Parent(Path.Combine(stageRoot, "staged-readback"), route.Candidate));
            Assert.Equal(route.Expected, Head(route.Public, route.Branch));
            AddLabel(route.Candidate, candidateLabel);
            var physicalUpload = Path.Combine(stageRoot, "backend-data", route.Project.ToLowerInvariant() + "-upload");
            var candidateUpload = OperatingSystem.IsWindows()
                ? new Uri(physicalUpload) : new UriBuilder(Uri.UriSchemeFile, "", -1, physicalUpload).Uri;
            Dolt(route.Public, "remote", "add", "candidate-upload", candidateUpload.AbsoluteUri);
            Configure(Path.Combine(route.Root, "config"));
            File.WriteAllText(Path.Combine(route.Root, "seed.json"), JsonSerializer.Serialize(new
            {
                nodeId = route.NodeId, projectId = route.ProjectId, hubEpoch = 3, targetBranch = route.Branch
            }, Json));
            observations.Add(new { stagedProject = route.Project, route.Branch, route.Expected, route.Candidate, receiptFile, receiptSha256 = Hash(receiptFile) });
        }

        /// <summary>Persists an original blocked review in the owned SQLite store before requests are exercised.</summary>
        private void PrepareReview()
        {
            using var store = OpenReview(SqliteOpenMode.ReadWriteCreate);
            Phase0Task004NativeStateStore.Execute(store, "CREATE TABLE review (id TEXT PRIMARY KEY, project TEXT NOT NULL, branch TEXT NOT NULL, state TEXT NOT NULL) STRICT");
            Phase0Task004NativeStateStore.Execute(store, "INSERT INTO review VALUES (@p0,'Atlas','main','needs_review')", ReviewId.ToString());
        }

        /// <summary>Checks all four wrong project/branch orientations before any successful publication.</summary>
        private void AssertRefusals()
        {
            var initialAtlas = ReadPublisher(atlas).GetRawText();
            var initialOther = ReadPublisher(other).GetRawText();
            var initial = ReadPublicationState();
            foreach (var (route, projectId, branch) in new[]
            {
                (atlas, other.ProjectId, "feature"), (atlas, atlas.ProjectId, "main"),
                (other, atlas.ProjectId, "main"), (other, other.ProjectId, "feature")
            })
            {
                var reply = Request(route, projectId, branch, Guid.NewGuid());
                Assert.Equal(403, reply.GetProperty("status").GetInt32());
                Assert.Equal("unauthorized_project", reply.GetProperty("reply").GetProperty("code").GetString());
                Assert.Equal(initialAtlas, ReadPublisher(atlas).GetRawText());
                Assert.Equal(initialOther, ReadPublisher(other).GetRawText());
                var after = ReadPublicationState();
                Assert.Equal((initial.LocalMain, initial.ReviewId, initial.State), (after.LocalMain, after.ReviewId, after.State));
                Assert.Equal(initial.PublicRefs.OrderBy(pair => pair.Key), after.PublicRefs.OrderBy(pair => pair.Key));
                observations.Add(new { deniedRole = route.Project, projectId, branch, reply });
            }
        }

        /// <summary>Confirms an independently reopened durable receipt owns exactly the requested ref move.</summary>
        private void AssertPublicationRecord(Route route, Guid request)
        {
            var state = ReadPublisher(route);
            Assert.Equal(8, state.GetProperty("generation").GetInt64());
            var intent = Assert.Single(state.GetProperty("intents").EnumerateArray());
            Assert.Equal(request.ToString(), intent.GetProperty("requestId").GetString());
            Assert.Equal(route.ProjectId.ToString(), intent.GetProperty("projectId").GetString());
            Assert.Equal(route.NodeId.ToString(), intent.GetProperty("nodeId").GetString());
            Assert.Equal(route.Branch, intent.GetProperty("branch").GetString());
            Assert.Equal(route.Expected, intent.GetProperty("expected").GetString());
            Assert.Equal(route.Candidate, intent.GetProperty("candidate").GetString());
            Assert.Equal(route.Candidate, intent.GetProperty("publishedHead").GetString());
            observations.Add(new { durableProject = route.Project, state });
        }

        /// <summary>Sends a protected request with the existing Task003 TLS and scoped fixture role.</summary>
        private JsonElement Request(Route route, Guid projectId, string branch, Guid requestId)
        {
            var input = JsonSerializer.Serialize(new
            {
                requestId, projectId, branch, hubEpoch = 3, candidateHead = route.Candidate, expectedPublishedHead = route.Expected
            }, Json);
            var response = Parse(Run(dotnet, root, [publisher, "request", route.Origin, route.Ca, route.Pin], [route.Reference, input]));
            Assert.Equal("2.0", response.GetProperty("version").GetString());
            return response;
        }

        /// <summary>Starts the exact guarded publisher with an independently observed loopback endpoint.</summary>
        private void Start(Route route)
        {
            var server = Process.Start(StartInfo(dotnet, route.Root, [publisher, route.Root, dolt, "None"]))!;
            route.Server = server;
            route.Error = server.StandardError.ReadToEndAsync();
            server.StandardInput.WriteLine(route.Reference);
            server.StandardInput.Flush();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var ready = server.StandardOutput.ReadLineAsync(deadline.Token).AsTask().GetAwaiter().GetResult();
            if (ready is null)
                Assert.Fail($"Owned {route.Project} publisher did not become ready. {Safe(route.Error.GetAwaiter().GetResult())}");
            var hint = Parse(ready!);
            route.Origin = hint.GetProperty("origin").GetString()!;
            route.Ca = hint.GetProperty("caPath").GetString()!;
            route.Pin = hint.GetProperty("pin").GetString()!;
            var endpoint = new Uri(route.Origin);
            Assert.Equal(("https", "127.0.0.1", "/"), (endpoint.Scheme, endpoint.Host, endpoint.AbsolutePath));
            Assert.Equal(server.Id, hint.GetProperty("pid").GetInt32());
            Assert.Equal(Path.GetFullPath(route.Root), Path.GetDirectoryName(Path.GetFullPath(route.Ca)));
            Assert.Equal(32, Convert.FromBase64String(route.Pin).Length);
            observations.Add(new { startedProject = route.Project, server.Id, endpoint.Port, caSha256 = Hash(route.Ca) });
        }

        /// <summary>Stops and records teardown of only the process owned by the specified route.</summary>
        private void Stop(Route route)
        {
            if (route.Server is not { } server) return;
            using (server)
            {
                try
                {
                    if (!server.HasExited)
                    {
                        server.StandardInput.Close();
                        if (!server.WaitForExit(5000))
                        {
                            server.Kill(entireProcessTree: true);
                            Assert.True(server.WaitForExit(5000), "Owned publication process did not exit.");
                        }
                    }
                    observations.Add(new { stoppedProject = route.Project, server.Id, server.ExitCode, stderr = Safe(route.Error!.GetAwaiter().GetResult()) });
                    Assert.Equal(0, server.ExitCode);
                }
                finally { route.Server = null; }
            }
        }

        /// <summary>Reads the publisher SQLite database through its independent observer executable path.</summary>
        private JsonElement ReadPublisher(Route route) => Parse(Run(dotnet, root, [publisher, "read", route.Root]));

        /// <summary>Commits a test-fixture change in the specified isolated native repository.</summary>
        private void Change(string repo, string sql, string message)
        {
            Dolt(repo, "sql", "-q", sql);
            Dolt(repo, "add", "fixture");
            Dolt(repo, "commit", "-m", message);
        }

        /// <summary>Reads one actual immutable ref or parent without inference from the request.</summary>
        private string Head(string repo, string branch) => Value(repo, $"SELECT DOLT_HASHOF('{branch}') AS hash");

        /// <summary>Reads a single parent and fails if a candidate has zero or multiple parents.</summary>
        private string Parent(string repo, string hash)
            => Value(repo, $"SELECT parent_hash FROM dolt_commit_ancestors AS OF '{hash}' WHERE commit_hash='{hash}'");

        /// <summary>Reads a single scalar below its exact CSV header.</summary>
        private string Value(string repo, string query)
            => Assert.Single(Dolt(repo, "sql", "-r", "csv", "-q", query)
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1));

        /// <summary>Maps a unique fixture hash to a fixed original contract label.</summary>
        private void AddLabel(string hash, string label)
        {
            Assert.Matches("^[0-9a-v]{32}$", hash);
            labels.Add(hash, label);
        }

        /// <summary>Uses a fresh, nonpooled handle for each durable review observation.</summary>
        private SqliteConnection OpenReview(SqliteOpenMode mode)
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = review, Mode = mode, Pooling = false }.ToString());
            connection.Open();
            return connection;
        }

        /// <summary>Copies only the owned repository bytes and retains its source.</summary>
        private static void CopyRepository(string source, string destination)
        {
            CopyDirectory(source, destination);
            Assert.Equal(Hash(Path.Combine(source, ".dolt/noms/manifest")), Hash(Path.Combine(destination, ".dolt/noms/manifest")));
        }

        /// <summary>Copies disposable runtime or repository files while retaining the source.</summary>
        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (var path in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, path)));
            foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                File.Copy(path, Path.Combine(destination, Path.GetRelativePath(source, path)));
        }

        /// <summary>Writes only an isolated telemetry-disabled configuration without live user state.</summary>
        private static void Configure(string path)
        {
            var dir = Directory.CreateDirectory(Path.Combine(path, ".dolt"));
            File.WriteAllText(Path.Combine(dir.FullName, "config_global.json"),
                JsonSerializer.Serialize(new Dictionary<string, string> { ["metrics.disabled"] = "true" }));
        }

        /// <summary>Runs the pinned native client through the owned process environment.</summary>
        private string Dolt(string directory, params string[] arguments) => Run(dolt, directory, arguments);

        /// <summary>Runs fixture commands with bounded ownership and protected synthetic input.</summary>
        private string Run(string executable, string directory, string[] arguments, string[]? input = null, int timeoutSeconds = 40)
        {
            using var process = Process.Start(StartInfo(executable, directory, arguments))!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (input is not null)
                foreach (var line in input) process.StandardInput.WriteLine(line);
            process.StandardInput.Close();
            if (!process.WaitForExit(timeoutSeconds * 1000))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                Assert.Fail($"Owned {Path.GetFileName(executable)} fixture command exceeded its {timeoutSeconds}s budget.");
            }
            Assert.True(process.ExitCode == 0, $"Owned {Path.GetFileName(executable)} failed ({process.ExitCode}). {Safe(stderr.GetAwaiter().GetResult())} {Safe(stdout.GetAwaiter().GetResult())}");
            return Safe(stdout.GetAwaiter().GetResult());
        }

        /// <summary>Builds a credential-isolated process context for the owned fixture.</summary>
        private ProcessStartInfo StartInfo(string executable, string directory, string[] arguments)
        {
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("DOLT_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("QBRAIN_PHASE0_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["DOLT_ROOT_PATH"] = config.Replace('\\', '/');
            start.Environment["DOLT_DISABLE_VERSION_CHECKS"] = "true";
            start.Environment["DOLT_DISABLE_EVENT_FLUSH"] = "true";
            start.Environment["DOLT_DISABLE_CHUNK_JOURNAL"] = "true";
            if (OperatingSystem.IsWindows())
                start.Environment["PATH"] = "C:/msys64/mingw64/bin;" + start.Environment["PATH"];
            start.Environment["TEMP"] = root;
            start.Environment["TMP"] = root;
            return start;
        }

        /// <summary>Removes synthetic publisher references from any retained diagnostic.</summary>
        private string Safe(string value) => value.Replace(atlas.Reference, "[fixture reference omitted]", StringComparison.Ordinal)
            .Replace(other.Reference, "[fixture reference omitted]", StringComparison.Ordinal);

        /// <summary>Finds the owned bootstrap alongside the compiled fixture's test source.</summary>
        private static string Bootstrap([CallerFilePath] string source = "")
            => Path.Combine(Path.GetDirectoryName(source)!, "Initialize-Task007ReviewRouteFixture.ps1");

        /// <summary>Opens a detached JSON element from actual process output.</summary>
        private static JsonElement Parse(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }

        /// <summary>Computes SHA-256 over a named, closed fixture artifact.</summary>
        private static string Hash(string path)
        {
            using var contents = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(contents));
        }

        /// <summary>Reads a required Nuke invocation input and rejects missing fixture configuration.</summary>
        private static string Require(string name)
            => Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"Set owned B11 fixture input {name}.");

        /// <summary>Holds one immutable project/branch role and its run-owned native resources.</summary>
        private sealed class Route(string root, string project, string branch, Guid projectId)
        {
            internal string Root { get; } = root;
            internal string Public => Path.Combine(Root, "public");
            internal string Project { get; } = project;
            internal string Branch { get; } = branch;
            internal Guid ProjectId { get; } = projectId;
            internal Guid NodeId { get; } = Guid.NewGuid();
            internal string Reference { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            internal string Expected { get; set; } = "";
            internal string Candidate { get; set; } = "";
            internal string Origin { get; set; } = "";
            internal string Ca { get; set; } = "";
            internal string Pin { get; set; } = "";
            internal Process? Server { get; set; }
            internal Task<string>? Error { get; set; }
        }
    }
}
