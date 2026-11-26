using System.Diagnostics;
using System.Text.Json;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Exercises native process death, exclusive ownership and dirty Dolt recovery.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B9 exclusive-owner crash; FR-MCP-189, TR-MCP-FEDERATION-016,
/// TEST-MCP-237. Runs the disposable writer process without changing the Nuke-owned Dolt server.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task006NativeOwnerCrashTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private readonly Phase0Task006NativeSql _sql = new(output);

    /// <summary>Denies a competing Windows owner, then reopens the draft after forced owner death.</summary>
    [Fact]
    public async Task ExclusiveHandlesAndDoltDraftSurviveOwnerCrashBoundary()
    {
        Assert.True(OperatingSystem.IsWindows(), "This probe requires native Windows ownership semantics.");
        var root = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT");
        Assert.False(string.IsNullOrWhiteSpace(root));
        Assert.True(Path.IsPathFullyQualified(root));
        var run = Guid.NewGuid().ToString("N");
        var evidence = Directory.CreateDirectory(Path.Combine(root, "b9-owner-" + run));
        var lockPath = Path.Combine(evidence.FullName, "atlas.owner.lock");
        var mutexName = "Local\\QBrainAi.Phase0.Task006." + run;
        const string project = "ownercrash";
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        stores.CreateDoltDatabase(project);

        string connection;
        string common;
        string feature;
        string ownerHead;
        using (var writer = stores.OpenDolt(project))
        {
            connection = writer.ConnectionString;
            _sql.Read(writer, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, title varchar(256) NOT NULL)");
            _sql.Read(writer, "INSERT INTO todos VALUES ('T1','unchanged'), ('T2','base')");
            common = _sql.Commit(writer, "C0");
            _sql.Read(writer, "CALL DOLT_CHECKOUT('-b', 'feature/unpublished')");
            _sql.Read(writer, "UPDATE todos SET title='separate feature' WHERE id='T1'");
            feature = _sql.Commit(writer, "F1");
            _sql.Read(writer, "CALL DOLT_CHECKOUT('main')");
            _sql.Read(writer, "CALL DOLT_CHECKOUT('-b', 'owner/draft')");
            _sql.Read(writer, "UPDATE todos SET title='local history' WHERE id='T2'");
            ownerHead = _sql.Commit(writer, "A-local");
            _sql.Read(writer, "UPDATE todos SET title='draft' WHERE id='T2'");
        }

        var before = Inspect(stores, project, common, feature, ownerHead);
        Assert.NotEqual(before.Staged, before.Working);
        Assert.Equal("draft", before.Title);

        // Keep a non-owning handle to the named mutex during the crash, so its native state
        // belongs to one object across the first, competing and replacement processes.
        using var mutexAnchor = new Mutex(false, mutexName);
        using var first = StartOwner("edit", lockPath, mutexName, connection);
        try
        {
            var held = await ReadOwnerAsync(first, "held");
            Assert.True(held.GetProperty("fileHandle").GetBoolean());
            Assert.True(held.GetProperty("mutex").GetBoolean());
            Assert.Equal(1, held.GetProperty("rows").GetInt32());
            Assert.Equal("uncommitted-owner-edit", held.GetProperty("title").GetString());
            Assert.False(mutexAnchor.WaitOne(0));
            Assert.Equal(before, Inspect(stores, project, common, feature, ownerHead));

            using var competing = StartOwner("observe", lockPath, mutexName, connection);
            try
            {
                Assert.NotEqual(first.Id, competing.Id);
                var denied = await ReadOwnerAsync(competing, "sharing_violation");
                Assert.Equal(32, denied.GetProperty("HResult").GetInt32() & ushort.MaxValue);
                await WaitForExitAsync(competing);
                Assert.Equal(73, competing.ExitCode);
                Assert.False(first.HasExited);
                Assert.Equal(before, Inspect(stores, project, common, feature, ownerHead));
            }
            finally
            {
                await StopOwnedAsync(competing);
            }

            first.Kill(entireProcessTree: true);
            await WaitForExitAsync(first);
            Assert.True(first.HasExited);
            Assert.NotEqual(0, first.ExitCode);
            output.WriteLine(JsonSerializer.Serialize(new { boundary = "after_forced_exit", processId = first.Id, first.ExitCode, lockPath }));
            Assert.True(File.Exists(lockPath));

            using var replacement = StartOwner("observe", lockPath, mutexName, connection);
            try
            {
                Assert.NotEqual(first.Id, replacement.Id);
                using var recovery = await ReadOwnerDocumentAsync(replacement);
                var reopened = AssertObservation(replacement, recovery, "reopened");
                Assert.True(reopened.GetProperty("fileHandle").GetBoolean());
                Assert.True(reopened.GetProperty("mutex").GetBoolean());
                Assert.False(mutexAnchor.WaitOne(0));

                var ownerObservation = new Draft(reopened.GetProperty("head").GetString()!,
                    reopened.GetProperty("staged").GetString()!, reopened.GetProperty("working").GetString()!,
                    reopened.GetProperty("title").GetString()!);
                Assert.Equal(before, ownerObservation);
                Assert.Equal(before, Inspect(stores, project, common, feature, ownerHead));

                replacement.StandardInput.Close();
                await WaitForExitAsync(replacement);
                Assert.Equal(0, replacement.ExitCode);
            }
            finally
            {
                await StopOwnedAsync(replacement);
            }
        }
        finally
        {
            await StopOwnedAsync(first);
        }

        Assert.Equal(before, Inspect(stores, project, common, feature, ownerHead));
    }

    /// <summary>Independently checks the two protected refs, exact owner ancestry and current draft contents.</summary>
    /// <param name="stores">Factory for fresh connections to the Nuke-owned Dolt server.</param>
    /// <param name="project">The run-private database suffix.</param>
    /// <param name="common">The pinned common/main C0.</param>
    /// <param name="feature">The pinned separate F1.</param>
    /// <param name="ownerHead">The pinned unpublished A-local.</param>
    /// <returns>Exact versioned and working-set observations.</returns>
    private Draft Inspect(Phase0Task004NativeStateStore stores, string project, string common, string feature, string ownerHead)
    {
        using var reader = stores.OpenDolt(project);
        Assert.Equal(common, _sql.Cell(reader, "SELECT HASHOF('HEAD')"));
        Assert.Equal("base", _sql.Cell(reader, "SELECT title FROM todos WHERE id='T2'"));
        var refs = _sql.Read(reader, "SELECT name, hash FROM dolt_branches ORDER BY name").Single();
        Assert.Equal(new object?[][] { ["feature/unpublished", feature], ["main", common], ["owner/draft", ownerHead] },
            refs.ToArray());
        _sql.Read(reader, "CALL DOLT_CHECKOUT('owner/draft')");
        var parents = _sql.Read(reader, "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0", ownerHead).Single();
        Assert.Equal(common, Assert.Single(Assert.Single(parents)));
        var draft = new Draft(_sql.Cell(reader, "SELECT HASHOF('HEAD')"), _sql.Cell(reader, "SELECT DOLT_HASHOF_DB('STAGED')"),
            _sql.Cell(reader, "SELECT DOLT_HASHOF_DB('WORKING')"), _sql.Cell(reader, "SELECT title FROM todos WHERE id='T2'"));
        Assert.Equal(ownerHead, draft.Head);
        Assert.Equal(_sql.Cell(reader, "SELECT DOLT_HASHOF_DB('HEAD')"), draft.Staged);
        return draft;
    }

    /// <summary>Launches only the repository's disposable owner helper with scoped connection settings.</summary>
    /// <param name="mode">The helper operation, edit or observe.</param>
    /// <param name="lockPath">The retained fixture lock file.</param>
    /// <param name="mutexName">The fixture's unique Windows mutex.</param>
    /// <param name="connection">Verified loopback fixture connection supplied outside the command arguments.</param>
    /// <returns>The owned child process handle.</returns>
    private Process StartOwner(string mode, string lockPath, string mutexName, string connection)
    {
        var helper = Path.Combine(AppContext.BaseDirectory, "QBrainAi.ProcessTree.TestHelper.dll");
        var testBase = Path.ChangeExtension(typeof(Phase0Task006NativeOwnerCrashTests).Assembly.Location, null);
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "exec", "--runtimeconfig", testBase + ".runtimeconfig.json",
                     "--depsfile", testBase + ".deps.json", helper, "--federation-owner", lockPath, mutexName, mode })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["QBRAIN_TEST_FEDERATION_OWNER_CONNECTION"] = connection;
        var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start the disposable owner helper.");
        output.WriteLine(JsonSerializer.Serialize(new { processId = process.Id, executable = start.FileName, arguments = start.ArgumentList }));
        return process;
    }

    /// <summary>Reads and verifies an individual child observation without consuming the whole live stream.</summary>
    /// <param name="process">The owned test process.</param>
    /// <param name="expected">The expected boundary result.</param>
    /// <returns>A detached copy of the decoded evidence.</returns>
    private async Task<JsonElement> ReadOwnerAsync(Process process, string expected)
    {
        using var document = await ReadOwnerDocumentAsync(process);
        return AssertObservation(process, document, expected).Clone();
    }

    /// <summary>Retains the complete child envelope and verifies the emitting process and boundary.</summary>
    /// <param name="process">The actual launched child.</param>
    /// <param name="document">Evidence read from that child's standard output.</param>
    /// <param name="expected">The expected boundary result.</param>
    /// <returns>The evidence until its document is closed.</returns>
    private static JsonElement AssertObservation(Process process, JsonDocument document, string expected)
    {
        var row = document.RootElement;
        Assert.Equal(process.Id, row.GetProperty("processId").GetInt32());
        Assert.Equal(expected, row.GetProperty("result").GetString());
        return row;
    }

    /// <summary>Reads a bounded synchronization line before proceeding to the next process boundary.</summary>
    /// <param name="process">The actual launched child.</param>
    /// <returns>The raw observation parsed as JSON.</returns>
    private async Task<JsonDocument> ReadOwnerDocumentAsync(Process process)
    {
        var line = await process.StandardOutput.ReadLineAsync().WaitAsync(Deadline);
        if (line is null)
        {
            var error = await process.StandardError.ReadToEndAsync().WaitAsync(Deadline);
            throw new InvalidOperationException($"Owner process {process.Id} had no observation. {error}");
        }

        output.WriteLine(line);
        return JsonDocument.Parse(line);
    }

    /// <summary>Waits for a named child to exit and retains its actual status and diagnostics.</summary>
    /// <param name="process">The owned child process.</param>
    private async Task WaitForExitAsync(Process process)
    {
        await process.WaitForExitAsync().WaitAsync(Deadline);
        var error = await process.StandardError.ReadToEndAsync().WaitAsync(Deadline);
        output.WriteLine(JsonSerializer.Serialize(new { processId = process.Id, process.ExitCode, stderr = error }));
    }

    /// <summary>Reclaims an owned child only if a failed assertion left it running.</summary>
    /// <param name="process">The owned child process handle.</param>
    private static async Task StopOwnedAsync(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(Deadline);
        }
    }

    /// <summary>String-preserving native observations of an unpublished branch.</summary>
    /// <param name="Head">The history commit.</param>
    /// <param name="Staged">The staged root.</param>
    /// <param name="Working">The working-set root.</param>
    /// <param name="Title">The dirty row value.</param>
    private sealed record Draft(string Head, string Staged, string Working, string Title);
}