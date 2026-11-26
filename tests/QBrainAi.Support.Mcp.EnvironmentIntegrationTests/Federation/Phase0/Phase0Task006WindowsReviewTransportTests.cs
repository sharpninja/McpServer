using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Native round-trip observation of exact private review pins using disposable owned stock Dolt stores.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. Same-store lifecycle and GC use their separate owned worker.</remarks>
[Trait("Platform", "Windows")]
[Trait("Category", "EnvironmentIntegration")]
public sealed class Phase0Task006WindowsReviewTransportTests(ITestOutputHelper output)
{
    private static readonly string[] roles = ["base", "local", "incoming", "candidate"];
    private const string RefPrefix = "review/" + Phase0ReviewTransportContract.ReviewId + "/";
    private const string StockHash = "6738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A";
    private const string ClientHash = "A14186182672279AAA5DF8E88ADFCCB56922A74B7BF1FFD40CB411D306E59820";
    private const string HelperHash = "65CC9BD606C7DE06854B25ABF8C978B7AD077EA31FC11F91192D56FA778C2A72";

    /// <summary>Measures four shapes through authenticated private push and explicit fresh-receiver fetch.</summary>
    [Fact]
    public async Task AuthenticatedReviewPinRoundTrip()
    {
        var rootBase = Path.GetFullPath(Require("QBRAIN_PHASE0_TASK006_REVIEW_ROOT"));
        Assert.True(Directory.Exists(rootBase));
        var root = Directory.CreateDirectory(Path.Combine(rootBase, Guid.NewGuid().ToString("N"))).FullName;
        output.WriteLine("B6 Windows disposable transport case root: {0}", root);
        var donor = Require("QBRAIN_PHASE0_TASK006_REVIEW_DONOR");
        var dotnet = Require("QBRAIN_PHASE0_TASK006_REVIEW_DOTNET");
        var pwsh = Require("QBRAIN_PHASE0_TASK006_REVIEW_PWSH");
        var stock = Require("QBRAIN_PHASE0_TASK006_REVIEW_STOCK");
        var helper = Require("QBRAIN_PHASE0_TASK006_REVIEW_HELPER");
        var client = Path.Combine(donor, "dolt-task003-windows-amd64-r2.exe");
        Assert.Equal(StockHash, HashFile(stock));
        Assert.Equal(ClientHash, HashFile(client));
        Assert.Equal(HelperHash, HashFile(helper));
        var helperCopy = Path.Combine(root, "credential helper.ps1");
        File.Copy(helper, helperCopy);
        Assert.Equal(HelperHash, HashFile(helperCopy));
        var runtime = Path.Combine(root, "runtime");
        await PrepareRuntimeAsync(root, donor, pwsh, dotnet, runtime);
        foreach (var kind in new[] { "cell", "delete", "schema", "constraint" })
            await ObserveKindAsync(root, stock, client, pwsh, dotnet, helperCopy, runtime, kind);
    }

    /// <summary>Performs the native binding and saves every completed observation or exception point.</summary>
    private static async Task ObserveKindAsync(string root, string stock, string client, string pwsh, string dotnet,
        string helper, string runtime, string kind)
    {
        var home = Directory.CreateDirectory(Path.Combine(root, kind)).FullName;
        var stamp = new List<object>();
        var runner = new Phase0Task006ReviewTransport(home, stock, client, pwsh, dotnet, helper, runtime);
        Exception? failure = null;
        try
        {
            var source = await Init("source");
            var remote = await Init("remote");
            var discovery = await Init("default");
            var receiver = await Init("receiver");
            var other = await Init("other");
            var foreign = await Init("foreign");
            var pins = await SeedAsync(runner, source, other, foreign, kind, stamp);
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
            await runner.AttachAsync(noms);
            var seed = await TransferAll(source, "push");
            await runner.DetachAsync();
            var remoteSeeded = await ReadRemoteAsync();
            stamp.Add(new { seed, remoteSeeded });

            await runner.AttachAsync(noms);
            var repeat = await TransferAll(source, "push");
            await runner.DetachAsync();
            var remoteRepeated = await ReadRemoteAsync();
            stamp.Add(new { repeat, remoteRepeated });

            await runner.AttachAsync(noms);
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

            async Task<string> Init(string name)
            {
                var path = Directory.CreateDirectory(Path.Combine(home, name)).FullName;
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
            catch (Exception) when (failure is not null) { }
            finally
            {
                await runner.WriteReceiptAsync(new { kind, failureType = failure?.GetType().FullName, stamp });
            }
        }
    }

    /// <summary>Seeds the exact canonical four fixtures through the pinned stock CLI.</summary>
    private static async Task<IReadOnlyDictionary<string, string>> SeedAsync(Phase0Task006ReviewTransport runner,
        string source, string other, string foreign, string kind, List<object> stamp)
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