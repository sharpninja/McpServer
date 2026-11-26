using System.Diagnostics;
using System.Text.Json;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Exercises native process death, exclusive ownership and dirty Dolt recovery.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B9 exclusive-owner crash; FR-MCP-189, TR-MCP-FEDERATION-016,
/// TEST-MCP-237. Runs the disposable writer process without changing the Nuke-owned Dolt server.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed partial class Phase0Task006NativeOwnerCrashTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private readonly Phase0Task006NativeSql _sql = new(output);

    /// <summary>Writes a verified supplemental receipt reference into the raw xUnit output.</summary>
    /// <param name="value">The absolute receipt path and digest.</param>
    private void ReportSupplement(string value) => output.WriteLine(value);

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

    /// <summary>Crashes before history, after history, or after control commit and recovers exactly one result.</summary>
    /// <param name="boundary">The actual point where the first process is forcibly stopped before acknowledging.</param>
    [Theory]
    [InlineData("commit-before-history")]
    [InlineData("commit-after-history")]
    [InlineData("commit-after-receipt")]
    public async Task CommitRecoveryReturnsSingleOriginalHistoryAndReceipt(string boundary)
    {
        const string project = "commitcrash";
        const string control = "commitledger";
        const string request = "733477c8-974b-4877-9356-3a8b2ddcb948";
        const string title = "payload-1";
        var payload = HashPayload(title);
        var run = Guid.NewGuid().ToString("N");
        var root = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT");
        Assert.False(string.IsNullOrWhiteSpace(root));
        Assert.True(Path.IsPathFullyQualified(root));
        var evidence = Directory.CreateDirectory(Path.Combine(root, "b9-commit-" + run));
        var lockPath = Path.Combine(evidence.FullName, "atlas.owner.lock");
        var mutexName = "Local\\QBrainAi.Phase0.Task006." + run;
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        stores.CreateDoltDatabase(project);

        string connection;
        string parent;
        string feature;
        string featureDraft;
        using (var writer = stores.OpenDolt(project))
        {
            connection = writer.ConnectionString;
            _sql.Read(writer, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, title varchar(256) NOT NULL)");
            _sql.Read(writer, "INSERT INTO todos VALUES ('T1','original'), ('T2','base')");
            parent = _sql.Commit(writer, "C0");
            _sql.Read(writer, "CALL DOLT_BRANCH('public', 'main')");
            _sql.Read(writer, "CALL DOLT_CHECKOUT('-b', 'feature/unpublished')");
            _sql.Read(writer, "UPDATE todos SET title='feature committed' WHERE id='T2'");
            feature = _sql.Commit(writer, "F1");
            _sql.Read(writer, "UPDATE todos SET title='another agent draft' WHERE id='T2'");
            featureDraft = _sql.Cell(writer, "SELECT DOLT_HASHOF_DB('WORKING')");
            _sql.Read(writer, "CALL DOLT_CHECKOUT('main')");
            _sql.Read(writer, "UPDATE todos SET title=@p0 WHERE id='T1'", title);
        }

        string controlFile;
        using (var setup = stores.OpenLocal(control, create: true))
        {
            controlFile = setup.DataSource;
            Phase0Task004NativeStateStore.Execute(setup, """
                CREATE TABLE receipts (request TEXT PRIMARY KEY, branch TEXT NOT NULL, parent TEXT NOT NULL, payload TEXT NOT NULL, hash TEXT NOT NULL);
                CREATE TABLE intents (request TEXT PRIMARY KEY, branch TEXT NOT NULL, parent TEXT NOT NULL, payload TEXT NOT NULL, hash TEXT NOT NULL);
                """);
        }

        var environment = new Dictionary<string, string>
        {
            ["QBRAIN_TEST_FEDERATION_COMMIT_PARENT"] = parent,
            ["QBRAIN_TEST_FEDERATION_COMMIT_CONTROL"] = controlFile,
            ["QBRAIN_TEST_FEDERATION_COMMIT_PAYLOAD"] = payload,
        };
        var message = $"A1\n\nRequestId: {request}\nBranch: main\nParent: {parent}\nPayloadHash: {payload}";
        InspectCommit(stores, project, control, parent, feature, featureDraft, title, request, payload, message, null, false);

        string? crashedHash;
        using var first = StartOwner(boundary, lockPath, mutexName, connection, environment);
        try
        {
            var marker = await ReadCommitBoundaryAsync(first, boundary);
            crashedHash = marker.GetProperty("hash").GetString();
            Assert.Equal(boundary != "commit-before-history", crashedHash is not null);
            Assert.False(first.HasExited);
            InspectCommit(stores, project, control, parent, feature, featureDraft, title, request, payload, message,
                crashedHash, boundary == "commit-after-receipt");

            first.Kill(entireProcessTree: true);
            await WaitForExitAsync(first);
            Assert.True(first.HasExited);
            Assert.NotEqual(0, first.ExitCode);
            Assert.Empty(await first.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken).WaitAsync(Deadline, TestContext.Current.CancellationToken));
            InspectCommit(stores, project, control, parent, feature, featureDraft, title, request, payload, message,
                crashedHash, boundary == "commit-after-receipt");
        }
        finally
        {
            await StopOwnedAsync(first);
        }

        var result = await RetryCommitAsync(lockPath, mutexName, connection, environment, first.Id, "acknowledged");
        var hash = Assert.IsType<string>(result.GetProperty("hash").GetString());
        Assert.Equal(crashedHash is null ? 0 : 1, result.GetProperty("scanned").GetInt32());
        Assert.Equal(crashedHash is null, result.GetProperty("created").GetBoolean());
        if (crashedHash is not null)
        {
            Assert.Equal(crashedHash, hash);
        }

        InspectCommit(stores, project, control, parent, feature, featureDraft, title, request, payload, message, hash, true);

        var repeated = await RetryCommitAsync(lockPath, mutexName, connection, environment,
            result.GetProperty("processId").GetInt32(), "acknowledged");
        Assert.Equal(hash, repeated.GetProperty("hash").GetString());
        Assert.Equal(1, repeated.GetProperty("scanned").GetInt32());
        Assert.False(repeated.GetProperty("created").GetBoolean());

        environment["QBRAIN_TEST_FEDERATION_COMMIT_PAYLOAD"] = HashPayload("payload-2");
        var conflict = await RetryCommitAsync(lockPath, mutexName, connection, environment,
            repeated.GetProperty("processId").GetInt32(), "request_id_conflict");
        Assert.Equal(409, conflict.GetProperty("status").GetInt32());
        Assert.Equal(1, conflict.GetProperty("scanned").GetInt32());
        InspectCommit(stores, project, control, parent, feature, featureDraft, title, request, payload, message, hash, true);
    }

    /// <summary>Reads native main history, the protected branches and the exact operational tuples independently.</summary>
    /// <param name="stores">The run's verified Dolt and SQLite store factory.</param>
    /// <param name="project">The fixture database suffix.</param>
    /// <param name="control">The fixture control store suffix.</param>
    /// <param name="parent">The frozen original C0.</param>
    /// <param name="feature">The frozen protected F1.</param>
    /// <param name="featureDraft">The protected other agent's original working-set hash.</param>
    /// <param name="title">The committed or still-dirty owner payload value.</param>
    /// <param name="request">The exact immutable request ID.</param>
    /// <param name="payload">The predeclared fixture payload hash.</param>
    /// <param name="message">The complete expected commit trailer bytes.</param>
    /// <param name="hash">The measured A1, if history creation has occurred.</param>
    /// <param name="receipted">Whether receipt and intent have reached their durable boundary.</param>
    private void InspectCommit(Phase0Task004NativeStateStore stores, string project, string control,
        string parent, string feature, string featureDraft, string title, string request, string payload, string message,
        string? hash, bool receipted)
    {
        using var observer = stores.OpenDolt(project);
        Assert.Equal(hash ?? parent, _sql.Cell(observer, "SELECT HASHOF('HEAD')"));
        Assert.Equal(title, _sql.Cell(observer, "SELECT title FROM todos WHERE id='T1'"));
        Assert.Equal("base", _sql.Cell(observer, "SELECT title FROM todos WHERE id='T2'"));
        var refs = _sql.Read(observer, "SELECT name, hash FROM dolt_branches ORDER BY name").Single();
        Assert.Equal(new object?[][] { ["feature/unpublished", feature], ["main", hash ?? parent], ["public", parent] }, refs.ToArray());
        var history = _sql.Read(observer, """
            SELECT l.commit_hash, l.message, a.parent_hash
            FROM dolt_log AS l
            JOIN dolt_commit_ancestors AS a ON a.commit_hash=l.commit_hash
            WHERE l.commit_hash<>@p0 AND a.parent_hash=@p0
            """, parent).Single();
        if (hash is null)
        {
            Assert.Empty(history);
            Assert.NotEqual(_sql.Cell(observer, "SELECT DOLT_HASHOF_DB('HEAD')"), _sql.Cell(observer, "SELECT DOLT_HASHOF_DB('WORKING')"));
        }
        else
        {
            Assert.Equal(new object?[] { hash, message, parent }, Assert.Single(history));
            Assert.Equal(_sql.Cell(observer, "SELECT DOLT_HASHOF_DB('HEAD')"), _sql.Cell(observer, "SELECT DOLT_HASHOF_DB('WORKING')"));
        }

        _sql.Read(observer, "CALL DOLT_CHECKOUT('feature/unpublished')");
        Assert.Equal(featureDraft, _sql.Cell(observer, "SELECT DOLT_HASHOF_DB('WORKING')"));
        Assert.Equal("another agent draft", _sql.Cell(observer, "SELECT title FROM todos WHERE id='T2'"));

        using var database = stores.OpenLocal(control);
        foreach (var table in new[] { "receipts", "intents" })
        {
            var sql = $"SELECT request,branch,parent,payload,hash FROM {table}";
            using var command = Phase0Task004NativeStateStore.Command(database, sql);
            using var rows = command.ExecuteReader();
            var retained = new List<string[]>();
            while (rows.Read())
            {
                retained.Add(Enumerable.Range(0, rows.FieldCount).Select(rows.GetString).ToArray());
            }

            output.WriteLine(JsonSerializer.Serialize(new { table, sql, rows = retained }));
            if (receipted)
            {
                Assert.Equal(new[] { request, "main", parent, payload, hash }, Assert.Single(retained));
            }
            else
            {
                Assert.Empty(retained);
            }
        }
    }

    /// <summary>Launches a distinct owner to recover or refuse the requested payload and proves its exit.</summary>
    /// <param name="lockPath">The retained ownership lock file.</param>
    /// <param name="mutexName">The same project ownership mutex.</param>
    /// <param name="connection">The owned loopback Dolt connection.</param>
    /// <param name="environment">The fixed parent, control and payload tuple.</param>
    /// <param name="previousPid">The prior owner that already exited.</param>
    /// <param name="expected">The required native reply marker.</param>
    /// <returns>The emitted acknowledgement or conflict.</returns>
    private async Task<JsonElement> RetryCommitAsync(string lockPath, string mutexName, string connection,
        IReadOnlyDictionary<string, string> environment, int previousPid, string expected)
    {
        using var replacement = StartOwner("commit-retry", lockPath, mutexName, connection, environment);
        try
        {
            Assert.NotEqual(previousPid, replacement.Id);
            var reply = await ReadCommitBoundaryAsync(replacement, expected);
            await WaitForExitAsync(replacement);
            Assert.Equal(0, replacement.ExitCode);
            Assert.Empty(await replacement.StandardOutput.ReadToEndAsync().WaitAsync(Deadline));
            return reply;
        }
        finally
        {
            await StopOwnedAsync(replacement);
        }
    }

    /// <summary>Retains every native command observation until the owning process reaches the exact boundary.</summary>
    /// <param name="process">The disposable process handle.</param>
    /// <param name="boundary">The fixed result expected at that boundary.</param>
    /// <returns>The verified result envelope.</returns>
    private async Task<JsonElement> ReadCommitBoundaryAsync(Process process, string boundary)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < Deadline)
        {
            using var observation = await ReadOwnerDocumentAsync(process);
            Assert.Equal(process.Id, observation.RootElement.GetProperty("processId").GetInt32());
            if (observation.RootElement.TryGetProperty("result", out _))
            {
                return AssertObservation(process, observation, boundary).Clone();
            }
        }

        throw new TimeoutException($"Owner process {process.Id} did not reach {boundary}.");
    }

    /// <summary>Computes the digest of the fixed fixture's canonical row change before any commit runs.</summary>
    /// <param name="title">The caller's intended title scalar.</param>
    /// <returns>The exact SHA-256 written into the history trailer.</returns>
    private static string HashPayload(string title) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("T1.title=" + title)));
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
    /// <param name="environment">Additional fixed fixture parameters for commit attempts.</param>
    /// <returns>The owned child process handle.</returns>
    private Process StartOwner(string mode, string lockPath, string mutexName, string connection,
        IReadOnlyDictionary<string, string>? environment = null)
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
        if (environment is not null)
        {
            foreach (var parameter in environment)
            {
                start.Environment[parameter.Key] = parameter.Value;
            }
        }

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