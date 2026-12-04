using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Native round-trip observation of exact private review pins using disposable owned stock Dolt stores.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. Same-store lifecycle and GC use their separate owned worker.
/// 2026-12-04 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
/// Selects independent platform runtime pins while retaining identical case inputs and assertions.</remarks>
[Trait("Category", "EnvironmentIntegration")]
public sealed class Phase0Task006WindowsReviewTransportTests(ITestOutputHelper output)
{
    private static readonly string[] roles = ["base", "local", "incoming", "candidate"];
    private const string RefPrefix = "review/" + Phase0ReviewTransportContract.ReviewId + "/";
    private const string StockHash = "6738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A";
    private const string ClientHash = "A14186182672279AAA5DF8E88ADFCCB56922A74B7BF1FFD40CB411D306E59820";
    private const string HelperHash = "65CC9BD606C7DE06854B25ABF8C978B7AD077EA31FC11F91192D56FA778C2A72";
    private const string LinuxStockHash = "EFD76F2FC49872949BE32DC925D695E6A73BCD0402BEC874A8BBF90912A3A9D4";
    private const string LinuxClientHash = "17A1414D6887B6691E0D16CF344119FCEE47E050C961073BD1572101D0A75834";
    private const string LinuxHelperHash = "E3A065E1938786FF7C9D87A1AEC322BB2EFDFE834EBDC2105DC7868422F7B998";

    /// <summary>Measures four shapes through authenticated private push and explicit fresh-receiver fetch.</summary>
    [Fact]
    public Task AuthenticatedReviewPinRoundTrip() => RunAsync(output, retain: false);

    /// <summary>Runs the identical transport fixture, optionally continuing through the ordered retention oracle.</summary>
    /// <remarks>2026-11-27: TASK-FEDPH0-006, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007, TEST-MCP-228. Validate the explicitly configured local fixture root before creating owned paths.</remarks>
    internal static async Task RunAsync(ITestOutputHelper output, bool retain, string? selectedKind = null)
    {
        Assert.True(OperatingSystem.IsWindows() || OperatingSystem.IsLinux());
        var windows = OperatingSystem.IsWindows();
        var configuredRoot = Require("QBRAIN_PHASE0_TASK006_REVIEW_ROOT");
        var rootBase = Path.GetFullPath(configuredRoot);
        if (windows) VerifyWindowsRoot(configuredRoot, rootBase);
        else VerifyLinuxRoot(configuredRoot, rootBase);
        var root = Directory.CreateDirectory(Path.Combine(rootBase, Guid.NewGuid().ToString("N"))).FullName;
        output.WriteLine("B6 disposable transport case root: {0}", root);
        var donor = Require("QBRAIN_PHASE0_TASK006_REVIEW_DONOR");
        var dotnet = Require("QBRAIN_PHASE0_TASK006_REVIEW_DOTNET");
        var pwsh = Require("QBRAIN_PHASE0_TASK006_REVIEW_PWSH");
        var stock = Require("QBRAIN_PHASE0_TASK006_REVIEW_STOCK");
        var helper = Require("QBRAIN_PHASE0_TASK006_REVIEW_HELPER");
        var client = windows ? Path.Combine(donor, "dolt-task003-windows-amd64-r2.exe") : Require("QBRAIN_PHASE0_TASK006_REVIEW_CLIENT");
        var helperHash = windows ? HelperHash : LinuxHelperHash;
        Assert.Equal(windows ? StockHash : LinuxStockHash, HashFile(stock));
        Assert.Equal(windows ? ClientHash : LinuxClientHash, HashFile(client));
        Assert.Equal(helperHash, HashFile(helper));
        var helperCopy = Path.Combine(root, "credential helper.ps1");
        File.Copy(helper, helperCopy);
        Assert.Equal(helperHash, HashFile(helperCopy));
        var runtime = windows ? Path.Combine(root, "runtime") : ReadLinuxRuntime();
        if (windows)
            await PrepareRuntimeAsync(root, donor, pwsh, dotnet, runtime);
        var ownerRoot = retain ? PrepareOwnerWorkspace(root, stock, windows) : null;
        string[] cases = selectedKind is null ? ["cell", "delete", "schema", "constraint"] : [selectedKind];
        foreach (var kind in cases)
            await ObserveKindAsync(root, stock, client, pwsh, dotnet, helperCopy, runtime, kind, ownerRoot);
    }

    /// <summary>Applies the previous Windows fixed-drive and reparse-point oracle.</summary>
    private static void VerifyWindowsRoot(string configuredRoot, string rootBase)
    {
        var driveRoot = Path.GetPathRoot(rootBase);
        var driveQualified = Path.IsPathFullyQualified(configuredRoot) &&
            driveRoot is { Length: 3 } && driveRoot[1] == ':';
        var driveType = driveQualified ? new DriveInfo(driveRoot!).DriveType : DriveType.Unknown;
        var directoryChain = new List<FileAttributes>();
        if (driveType == DriveType.Fixed)
        {
            for (var directory = new DirectoryInfo(rootBase); directory is not null; directory = directory.Parent)
                directoryChain.Add(directory.Attributes);
        }
        Phase0CandidateRetentionContract.AssertWindowsFixtureRoot(driveQualified, driveType, directoryChain);
    }

    /// <summary>Requires an existing local fixed filesystem and an unsymlinked fixture ancestry.</summary>
    private static void VerifyLinuxRoot(string configuredRoot, string rootBase)
    {
        Assert.True(Path.IsPathFullyQualified(configuredRoot));
        var mount = DriveInfo.GetDrives().Where(drive => rootBase == Path.TrimEndingDirectorySeparator(drive.Name)
            || rootBase.StartsWith(Path.EndsInDirectorySeparator(drive.Name) ? drive.Name : drive.Name + "/", StringComparison.Ordinal))
            .MaxBy(drive => drive.Name.Length);
        Assert.Equal(DriveType.Fixed, Assert.IsType<DriveInfo>(mount).DriveType);
        for (var directory = new DirectoryInfo(rootBase); directory is not null; directory = directory.Parent)
        {
            Assert.True(directory.Exists, directory.FullName);
            Assert.False(directory.Attributes.HasFlag(FileAttributes.ReparsePoint), directory.FullName);
        }
    }

    /// <summary>Verifies the native compiler's exact output images before the test launches them.</summary>
    private static string ReadLinuxRuntime()
    {
        var runtime = Require("QBRAIN_PHASE0_TASK006_REVIEW_RUNTIME");
        Assert.True(Path.IsPathFullyQualified(runtime));
        Assert.Equal(Require("QBRAIN_PHASE0_TASK006_REVIEW_GATEWAY_SHA256"),
            HashFile(Path.Combine(runtime, "src/gateway/bin/Release/net10.0/NativeLoopbackGateway.dll")));
        Assert.Equal(Require("QBRAIN_PHASE0_TASK006_REVIEW_BACKEND_SHA256"),
            HashFile(Path.Combine(runtime, "owned-review-backend")));
        return runtime;
    }

    /// <summary>Creates a registry under the verified fixture root and retains the Windows stock artifacts.</summary>
    /// <remarks>2026-11-27: TASK-FEDPH0-006, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007, TEST-MCP-228. The owned child remains a direct directory on the verified drive.</remarks>
    private static string PrepareOwnerWorkspace(string root, string stock, bool windows)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "owned"));
        Assert.Equal(Path.GetPathRoot(root), Path.GetPathRoot(directory.FullName), ignoreCase: true);
        Assert.Equal(0, (int)(directory.Attributes & FileAttributes.ReparsePoint));
        if (!windows) return directory.FullName;
        var cache = Path.Combine(Phase0Task006OwnedRetentionStore.Registry(directory.FullName), "runtime");
        var binaryFolder = Directory.CreateDirectory(Path.Combine(cache, "dolt-windows-amd64", "bin"));
        var archive = Require("QBRAIN_PHASE0_TASK006_REVIEW_ARCHIVE");
        const string archiveHash = "E23523E25F865EB7D8AA98BC5E318D377342172643DFDED0B5E8D6C30D0355BE";
        Assert.Equal(archiveHash, HashFile(archive));
        var targetArchive = Path.Combine(cache, "dolt-windows-amd64.zip");
        var targetImage = Path.Combine(binaryFolder.FullName, "dolt.exe");
        File.Copy(archive, targetArchive);
        File.Copy(stock, targetImage);
        Assert.Equal(archiveHash, HashFile(targetArchive));
        Assert.Equal(StockHash, HashFile(targetImage));
        return directory.FullName;
    }

    /// <summary>Performs the native binding and saves every completed observation or exception point.</summary>
    private static async Task ObserveKindAsync(string root, string stock, string client, string pwsh, string dotnet,
        string helper, string runtime, string kind, string? ownerRoot)
    {
        var home = Directory.CreateDirectory(Path.Combine(root, kind)).FullName;
        var stamp = new List<object>();
        var runner = new Phase0Task006ReviewTransport(home, stock, client, pwsh, dotnet, helper, runtime, lifecycle: ownerRoot is not null);
        IPhase0Task006RetentionStore? sourceOwner = null, remoteOwner = null;
        FileStream? sourceLease = null, remoteLease = null;
        Phase0Task006WindowsRetentionProbe? retention = null;
        Exception? failure = null;
        try
        {
            if (ownerRoot is not null)
            {
                if (OperatingSystem.IsWindows())
                {
                    var checkout = Path.GetFullPath(Require("QBRAIN_PHASE0_TASK006_REVIEW_CHECKOUT"));
                    sourceOwner = await Phase0Task006OwnedRetentionStore.StartAsync(checkout, ownerRoot, pwsh, "source");
                    remoteOwner = await Phase0Task006OwnedRetentionStore.StartAsync(checkout, ownerRoot, pwsh, "remote");
                }
                else
                {
                    sourceOwner = await Phase0Task006LinuxRetentionStore.StartAsync(home, stock, "source");
                    remoteOwner = await Phase0Task006LinuxRetentionStore.StartAsync(home, stock, "remote");
                }
                await sourceOwner.StopAsync();
                await remoteOwner.StopAsync();
                AcquireLeases();
            }
            var source = await Init("source", sourceOwner);
            var remote = await Init("remote", remoteOwner);
            if (sourceOwner is not null && remoteOwner is not null)
            {
                sourceOwner.AssertOfflineLease(Assert.IsType<FileStream>(sourceLease));
                remoteOwner.AssertOfflineLease(Assert.IsType<FileStream>(remoteLease));
            }
            var discovery = await Init("default");
            var receiver = await Init("receiver");
            var other = await Init("other");
            var foreign = await Init("foreign");
            string? initialSchemaCsv = null;
            var pins = await SeedAsync(runner, source, other, foreign, kind, stamp, receipt => initialSchemaCsv = receipt);
            var remoteMain = await HeadAsync(runner, remote);
            var protectedBefore = await ProtectedAsync(runner, source, other, foreign);
            var sourceRead = new Phase0ReviewTransferRead(source, await ReadRefsAsync(runner, source, selectedOnly: true),
                await ReadArtifactAsync(runner, source, "main", RefPrefix + "candidate", kind, stamp));
            var remoteBefore = new Phase0ReviewTransferRead(remote, await ReadRefsAsync(runner, remote));
            var receiverBefore = new Phase0ReviewTransferRead(receiver, await ReadRefsAsync(runner, receiver, tracking: true));
            stamp.Add(new { sourceRead, remoteBefore, receiverBefore, protectedBefore });
            await runner.StartAsync();
            var uri = new Uri(runner.Origin, Phase0ReviewTransportContract.Repository);
            foreach (var local in new[] { source, discovery, receiver })
                await runner.LocalAsync(local, "remote", "add", "review", uri.AbsoluteUri);

            var noms = Path.Combine(remote, ".dolt", "noms");
            await Attach();
            var seed = await TransferAll(source, "push");
            await runner.DetachAsync();
            var remoteSeeded = await ReadRemoteAsync();
            stamp.Add(new { seed, remoteSeeded });

            if (sourceOwner is not null && remoteOwner is not null)
            {
                ReleaseLeases();
                Func<IPhase0Task006RetentionStore, bool, Phase0RetainedObject, Phase0RetainedObject>? recover =
                    kind == "schema" ? (owner, online, raw) => Phase0Task006RetentionSchemaRecovery.Recover(owner, online,
                        raw, runner, pins, Assert.IsType<string>(initialSchemaCsv), stamp) : null;
                retention = new Phase0Task006WindowsRetentionProbe(sourceOwner, remoteOwner, runner, kind,
                    Path.Combine(home, "review-control.sqlite"), other, foreign, pins, remoteMain, RoundTripAsync, stamp, recover);
                Phase0CandidateRetentionContract.AssertRetention(retention, kind);
            }
            else
            {
                await RoundTripAsync();
            }

            async Task RoundTripAsync()
            {
                AcquireLeases();
                await Attach();
                var repeat = await TransferAll(source, "push");
                await runner.DetachAsync();
                var remoteRepeated = await ReadRemoteAsync();
                stamp.Add(new { repeat, remoteRepeated });

                await Attach();
                var discover = await runner.TransferAsync(discovery, "fetch", branch: null);
                var fetch = await TransferAll(receiver, "fetch");
                await runner.DetachAsync();
                var discovered = new Phase0ReviewTransferRead(discovery, await ReadRefsAsync(runner, discovery, tracking: true));
                var receiverRefs = await ReadRefsAsync(runner, receiver, tracking: true);
                await runner.LocalAsync(receiver, "branch", "verify-candidate", "review/" + RefPrefix + "candidate");
                var receiverAfter = new Phase0ReviewTransferRead(receiver, receiverRefs,
                    await ReadArtifactAsync(runner, receiver, "main", "verify-candidate", kind, stamp));
                var protectedAfter = await ProtectedAsync(runner, source, other, foreign);
                var scope = new Phase0ReviewTransportScope(runner.Origin, Phase0ReviewTransportContract.Repository,
                    source, remote, discovery, receiver);
                var observation = new Phase0ReviewTransportObservation(sourceRead, remoteBefore, seed, remoteSeeded, repeat,
                    remoteRepeated, discover, discovered, receiverBefore, fetch, receiverAfter, protectedBefore, protectedAfter);
                stamp.Add(observation);
                Phase0ReviewTransportContract.AssertRoundTrip(scope, pins, remoteMain, observation);
                if (ownerRoot is not null)
                {
                    using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await runner.StopGatewayAsync(exit.Token);
                }
                ReleaseLeases();
            }

            Task Attach() => runner.AttachAsync(noms, remoteOwner, remoteLease);

            async Task<string> Init(string name, IPhase0Task006RetentionStore? owner = null)
            {
                var path = Directory.CreateDirectory(owner?.Repository ?? Path.Combine(home, name)).FullName;
                await runner.LocalAsync(path, "init", "--name", "B6 Disposable Review", "--email", "b6-fixture@example.invalid");
                return path;
            }

            async Task<Phase0ReviewTransferCommand[]> TransferAll(string store, string verb)
            {
                var commands = new List<Phase0ReviewTransferCommand>();
                foreach (var role in roles) commands.Add(await runner.TransferAsync(store, verb, RefPrefix + role));
                return commands.ToArray();
            }

            async Task<Phase0ReviewTransferRead> ReadRemoteAsync() => new(remote, await ReadRefsAsync(runner, remote),
                await ReadArtifactAsync(runner, remote, "main", RefPrefix + "candidate", kind, stamp));
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            try { await runner.DisposeAsync(); }
            catch (Exception exception) when (failure is not null)
            {
                stamp.Add(new { stage = "transportCleanupFailure", error = exception.GetType().FullName });
            }
            finally
            {
                ReleaseLeases();
                try
                {
                    try
                    {
                        if (sourceOwner?.IsRunning == true) await sourceOwner.StopAsync();
                    }
                    finally
                    {
                        if (remoteOwner?.IsRunning == true) await remoteOwner.StopAsync();
                    }
                }
                catch (Exception exception)
                {
                    stamp.Add(new { stage = "ownedCleanupFailure", error = exception.GetType().FullName });
                    if (failure is null) throw;
                }
                finally
                {
                    if (sourceOwner is not null && remoteOwner is not null)
                        stamp.Add(new { stage = "lifecycle", local = sourceOwner.Evidence, remote = remoteOwner.Evidence });
                    await runner.WriteReceiptAsync(new { kind, failureType = failure?.GetType().FullName, stamp });
                }
            }
        }

        void AcquireLeases()
        {
            Assert.Null(sourceLease);
            Assert.Null(remoteLease);
            sourceLease = sourceOwner?.LeaseOffline();
            remoteLease = remoteOwner?.LeaseOffline();
        }

        void ReleaseLeases()
        {
            remoteLease?.Dispose();
            remoteLease = null;
            sourceLease?.Dispose();
            sourceLease = null;
        }
    }

    /// <summary>Seeds the exact canonical four fixtures through the pinned stock CLI.</summary>
    private static async Task<IReadOnlyDictionary<string, string>> SeedAsync(Phase0Task006ReviewTransport runner,
        string source, string other, string foreign, string kind, List<object> stamp, Action<string> schemaReadback)
    {
        await Sql(runner, source, kind == "constraint"
            ? "CREATE TABLE todos (id VARCHAR(64) NOT NULL PRIMARY KEY, code VARCHAR(8) NOT NULL, UNIQUE KEY UX_Code (code)); INSERT INTO todos VALUES ('T1','S');"
            : "CREATE TABLE todos (id VARCHAR(64) NOT NULL PRIMARY KEY, title VARCHAR(64) NOT NULL, priority VARCHAR(16) NOT NULL); INSERT INTO todos VALUES ('T1','original','low');");
        await CommitAsync(runner, source, "C0");
        var common = await HeadAsync(runner, source);
        await runner.LocalAsync(source, "branch", RefPrefix + "base", common);
        await runner.LocalAsync(source, "checkout", "-b", RefPrefix + "incoming");
        await Sql(runner, source, kind switch
        {
            "cell" => "UPDATE todos SET priority='high' WHERE id='T1'",
            "delete" => "DELETE FROM todos WHERE id='T1'",
            "schema" => "UPDATE todos SET title='17' WHERE id='T1'; ALTER TABLE todos MODIFY COLUMN title INT NOT NULL;",
            "constraint" => "INSERT INTO todos VALUES ('T3','D')",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        });
        await CommitAsync(runner, source, "A1");
        var incoming = await HeadAsync(runner, source);
        await runner.LocalAsync(source, "branch", "public-view", incoming);

        await runner.LocalAsync(source, "checkout", "main");
        await Sql(runner, source, kind switch
        {
            "constraint" => "INSERT INTO todos VALUES ('T2','D')",
            "schema" => "ALTER TABLE todos MODIFY COLUMN title VARCHAR(128) NOT NULL; UPDATE todos SET title='edited', priority='medium' WHERE id='T1';",
            _ => "UPDATE todos SET title='edited', priority='medium' WHERE id='T1'"
        });
        await CommitAsync(runner, source, "B1");
        var local = await HeadAsync(runner, source);
        await runner.LocalAsync(source, "branch", RefPrefix + "local", local);
        await runner.LocalAsync(source, "checkout", "-b", "feature", common);
        await Sql(runner, source, "CREATE TABLE feature_notes (note VARCHAR(64) PRIMARY KEY); INSERT INTO feature_notes VALUES ('protected feature');");
        await CommitAsync(runner, source, "F1");
        await runner.LocalAsync(source, "checkout", "main");
        await Sql(runner, source, "USE `source/feature`; INSERT INTO feature_notes VALUES ('protected draft');");

        await runner.LocalAsync(source, "checkout", "-b", RefPrefix + "candidate", local);
        var result = await Sql(runner, source, "SET SESSION dolt_allow_commit_conflicts=1; START TRANSACTION; "
            + $"CALL DOLT_MERGE('--no-commit','--no-ff','{RefPrefix}incoming');"
            + (kind == "schema" ? "SELECT base_schema,our_schema,their_schema,description FROM dolt_schema_conflicts;" : "")
            + "CALL DOLT_COMMIT('-a','--force','-m','K1 experiment');");
        if (kind == "schema") schemaReadback(result);
        var candidate = await HeadAsync(runner, source);
        Assert.NotEqual(local, candidate);
        stamp.Add(new { kind, common, local, incoming, candidate, originalMergeReceipt = result });
        await runner.LocalAsync(source, "checkout", "main");

        await Sql(runner, other, "CREATE TABLE todos (id VARCHAR(64) PRIMARY KEY); INSERT INTO todos VALUES ('unrelated project');");
        await CommitAsync(runner, other, "X0");
        await Sql(runner, foreign, "CREATE TABLE todos (id VARCHAR(64) PRIMARY KEY); INSERT INTO todos VALUES ('unrelated review');");
        await CommitAsync(runner, foreign, "foreign review");
        await runner.LocalAsync(foreign, "branch", "review/foreign/candidate");
        var names = roles.Select(Phase0ReviewTransportContract.Ref);
        return names.Zip(new[] { common, local, incoming, candidate }).ToDictionary();
    }

    /// <summary>Reads candidate root, exact DDL, rows and raw system tables in a fresh stock process.</summary>
    private static async Task<string> ReadArtifactAsync(Phase0Task006ReviewTransport runner, string store, string original,
        string branch, string kind, List<object> stamp)
    {
        await runner.LocalAsync(store, "checkout", branch);
        try
        {
            var roots = await Sql(runner, store, "SELECT HASHOF('HEAD'),DOLT_HASHOF_DB('HEAD'),DOLT_HASHOF_DB('STAGED'),DOLT_HASHOF_DB('WORKING')");
            var ddl = await Sql(runner, store, "SHOW CREATE TABLE todos");
            var rows = await Sql(runner, store, "SELECT * FROM todos ORDER BY id");
            var artifacts = await Sql(runner, store, kind switch
            {
                "cell" or "delete" => "SELECT * FROM dolt_conflicts_todos ORDER BY base_id",
                "schema" => "SELECT base_schema,our_schema,their_schema,description FROM dolt_schema_conflicts",
                _ => "SELECT * FROM dolt_constraint_violations_todos ORDER BY id"
            });
            if (kind == "schema")
                Assert.Empty(artifacts.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1));
            else
                Assert.NotEmpty(artifacts.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1));
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ddl, rows, artifacts }))));
            stamp.Add(new { store, branch, roots, ddl, rows, artifacts, sha256 = hash });
            return hash;
        }
        finally
        {
            await runner.LocalAsync(store, "checkout", original);
        }
    }

    /// <summary>Captures protected project heads, data and root state independently on each side of transport.</summary>
    private static async Task<Dictionary<string, string>> ProtectedAsync(Phase0Task006ReviewTransport runner,
        string source, string other, string foreign)
    {
        var answer = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, store, branch) in new[]
        {
            ("atlas/local-main", source, "main"), ("atlas/public-main", source, "public-view"),
            ("atlas/feature", source, "feature"), ("other/main", other, "main"), ("foreign/review", foreign, "review/foreign/candidate")
        })
        {
            var database = Path.GetFileName(store);
            var rows = await Sql(runner, store,
                $"USE `{database}/{branch}`; SELECT HASHOF('HEAD'),DOLT_HASHOF_DB('HEAD'),DOLT_HASHOF_DB('STAGED'),DOLT_HASHOF_DB('WORKING'); "
                + "SELECT commit_hash,message FROM dolt_log ORDER BY commit_hash; SELECT * FROM todos ORDER BY id;"
                + (branch == "feature" ? "SELECT * FROM feature_notes ORDER BY note;" : ""));
            if (branch == "feature") Assert.Contains("protected draft", rows);
            answer.Add(name, rows);
        }

        return answer;
    }

    /// <summary>Reads physical local or remote-tracking refs from the actual nominated repository.</summary>
    private static async Task<IReadOnlyDictionary<string, string>> ReadRefsAsync(Phase0Task006ReviewTransport runner,
        string store, bool selectedOnly = false, bool tracking = false)
    {
        var sql = tracking ? "SELECT name,hash FROM dolt_remote_branches ORDER BY name" : "SELECT name,hash FROM dolt_branches ORDER BY name";
        var answer = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in (await Sql(runner, store, sql)).Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var columns = line.Trim().Split(',');
            Assert.Equal(2, columns.Length);
            var name = columns[0];
            if (tracking)
            {
                Assert.StartsWith("remotes/review/", name);
                name = name["remotes/review/".Length..];
            }
            if (selectedOnly && !name.StartsWith(RefPrefix, StringComparison.Ordinal)) continue;
            answer.Add("refs/heads/" + name, columns[1]);
        }
        return answer;
    }

    /// <summary>Creates a durable stock Dolt commit through the local owned working copy.</summary>
    private static async Task CommitAsync(Phase0Task006ReviewTransport runner, string store, string message)
    {
        await runner.LocalAsync(store, "add", ".");
        await runner.LocalAsync(store, "commit", "-m", message);
    }

    /// <summary>Runs a local stock SQL session and returns its native CSV observation.</summary>
    private static Task<string> Sql(Phase0Task006ReviewTransport runner, string store, string sql) =>
        runner.LocalAsync(store, "sql", "-r", "csv", "-q", sql);

    /// <summary>Independently reads the current immutable head from SQL.</summary>
    private static async Task<string> HeadAsync(Phase0Task006ReviewTransport runner, string store) =>
        Assert.Single((await Sql(runner, store, "SELECT HASHOF('HEAD')")).Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1)).Trim();

    /// <summary>Builds the pinned transport helpers inside this Nuke TestGroups case.</summary>
    private static async Task PrepareRuntimeAsync(string root, string donor, string pwsh, string dotnet, string runtime)
    {
        var script = Path.Combine(Path.GetDirectoryName(SourcePath())!, "Initialize-Task006ReviewRetentionFixture.ps1");
        var start = new ProcessStartInfo(pwsh)
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = true
        };
        foreach (var value in new[] { "-NoProfile", "-NonInteractive", "-File", script, "-Donor", donor,
            "-OutputRoot", runtime, "-Dotnet", dotnet, "-Go", Require("QBRAIN_PHASE0_TASK006_REVIEW_GO"),
            "-GoCache", Require("QBRAIN_PHASE0_TASK006_REVIEW_GO_CACHE") })
            start.ArgumentList.Add(value);
        using var build = Process.Start(start) ?? throw new InvalidOperationException("Could not start the fixture compiler.");
        build.StandardInput.Close();
        var stdout = build.StandardOutput.ReadToEndAsync();
        var stderr = build.StandardError.ReadToEndAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            await build.WaitForExitAsync(timeout.Token);
            var log = await stdout + await stderr;
            await File.WriteAllTextAsync(Path.Combine(root, "runtime-build.log"), log);
            Assert.True(build.ExitCode == 0, log);
        }
        finally
        {
            if (!build.HasExited) build.Kill(entireProcessTree: true);
        }
    }

    /// <summary>Reads the stable absolute source anchor for the reviewed fixture script.</summary>
    private static string SourcePath([CallerFilePath] string path = "") => path;

    /// <summary>Reads one explicitly supplied disposable path.</summary>
    private static string Require(string environment) =>
        Assert.IsType<string>(Environment.GetEnvironmentVariable(environment));

    /// <summary>Hashes the executable or broker bytes without launching them.</summary>
    private static string HashFile(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }
}
