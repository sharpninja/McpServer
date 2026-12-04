using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>
/// Binds the shared worker-permission assertions to a checksum-pinned disposable Dolt 2.7.4 SQL server.
/// Raw SQL credentials remain in memory, never enter process arguments, and are used only through MySqlConnector.
/// </summary>
/// <remarks>
/// <list type="table">
/// <listheader><term>Date</term><description>Requirements; acceptance criterion; change and reason</description></listheader>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: added native SQL EXECUTE grants for worker-only remote seam procedures,
/// denied direct public/live ref writes, backend-only credentials and independent durable-state observations.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
    /// TR-MCP-FEDERATION-012; TEST-MCP-233: corrected the verified executable hash, normalized provider scalar
    /// readback, bound each worker procedure to the verified root definer and narrow per-procedure EXECUTE grant,
    /// drained redirected child output, and made initialization and shutdown timeouts fail closed before run-root
    /// cleanup.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: replaced synthetic qbrain state procedures with the exact pinned Dolt
/// DOLT_FETCH, DOLT_PUSH, DOLT_PULL and DOLT_BRANCH procedure and ordered-argument surfaces proven by the repaired
/// discriminating mock contract; bound worker calls to the approved private-target allowlist before SQL dispatch.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: added bounded cleanup retries after finite Dolt process termination so
/// transient Windows handle release cannot mask the unchanged native permission assertions.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: retained bounded output from credential-free fixture commands so a native
/// topology failure reports the exact engine error instead of an opaque exit code.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: encoded disposable Windows repositories as canonical absolute file URIs,
/// matching Dolt's supported local clone and remote contract.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: populated separate public and candidate file-remotes through native pushes
/// before cloning the public working copy, matching Dolt's file-remote storage model.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: configured non-secret local fixture authorship in the disposable public clone
/// so its upstream commit remains isolated from user or machine-level Dolt configuration.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: disabled event flushing only for disposable fixture child processes through
/// the pinned Dolt 2.7.4 environment contract, preventing detached send-metrics children from racing finite cleanup.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: replaced main-only state readback with independent native main, live,
/// integration, fetched-remote and candidate-remote observations so transfer assertions cannot pass from synthetic
/// post-call counters or the procedure return envelope.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: corrected local revision connections to Dolt 2.7.4's documented database@branch
/// syntax, including the integration/private slash branch used by the allowed worker pull.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: used the pinned engine's remotes/&lt;remote&gt;/&lt;branch&gt; SQL naming for
/// fetched-state readback and made an allowed worker procedure fail closed with its credential-free engine error.</description></item>
/// <item><term>2026-11-19</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: qualified native procedure calls against the base database so the pinned
/// go-mysql-server authorization path checks the existing routine grant without changing Dolt's active
/// integration/private revision or broadening worker SQL privileges.</description></item>
/// <item><term>2026-11-24</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: verify the Dolt 2.7.4 executable against the independent pin for
/// the Windows or Linux x64 platform before preparing the native worker fixture.</description></item>
/// <item><term>2026-11-24</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: require registered routine, verified role connection and fixture data
/// liveness, then classify the pinned SQL authorization response separately from pre-dispatch fixture policy.
/// </description></item>
/// <item><term>2026-11-24</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: observe physical public origin main separately from local SQL state,
/// matching its freshly fetched committed hash and row to the independently seeded C0.</description></item>
/// <item><term>2026-11-26</term><description>TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: capture the committed application-live ref before the case and
/// read it through a new SQL connection at every checkpoint, independently of the application row.</description></item>
/// </list>
/// The procedures expose only Task003's already-designed transfer seam effects. The existing fixture policy
/// guards worker public and live ref requests before SQL dispatch.
/// </remarks>
/// <param name="record">Receives only safe operation labels and typed fixture observations.</param>
internal sealed partial class Phase0WorkerPermissionNativeAdapter(Action<string> record) : IPhase0WorkerPermissionProbe, IDisposable
{
    private const string BinaryVariable = "MCP_PHASE0_DOLT_BINARY";
    private const string LiveHeadQuery = "SELECT name, hash FROM dolt_branches WHERE name='live'";
    private readonly string root = Path.Combine(Path.GetTempPath(), "qbrain-fedph0-task005-dolt-" + Guid.NewGuid().ToString("N"));
    private readonly string remoteRoot = Path.Combine(Path.GetTempPath(), "qbrain-fedph0-task005-remotes-" + Guid.NewGuid().ToString("N"));
    private readonly string ordinaryPassword = CreateSecret();
    private readonly string workerPassword = CreateSecret();
    private string? binaryPath;
    private Phase0WorkerPublicSeed? publicSeed;
    private int publicOriginRefresh;
    private Phase0WorkerLiveRevision? liveSeed;
    private int liveHeadReads;
    private Process? server;
    private (Phase0WorkerStartupDiagnostics Output, Stopwatch Elapsed) startup;
    private int port;
    private bool prepared;
    private bool disposed;

    /// <inheritdoc />
    public void Prepare()
    {
        if (prepared) throw new InvalidOperationException("Worker fixture may be prepared only once.");
        prepared = true;
        Directory.CreateDirectory(root);
        var binary = Environment.GetEnvironmentVariable(BinaryVariable);
        if (string.IsNullOrWhiteSpace(binary) || !File.Exists(binary))
        {
            throw new InvalidOperationException($"{BinaryVariable} must name the retained checksum-pinned Dolt 2.7.4 binary.");
        }
        Phase0DoltBinaryPin.AssertMatch(OperatingSystem.IsWindows(), OperatingSystem.IsLinux(),
            RuntimeInformation.ProcessArchitecture, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(binary))));
        binaryPath = binary;
        RunInitialization(binary);
        port = ReservePort();
        StartServer(binary);
        WaitForServer();
        CreatePermissionModel();
        CreateRemoteTopology(binary);
    }

    /// <inheritdoc />
    public bool HasRoutine(string procedure)
    {
        try
        {
            using var connection = new MySqlConnection(RootConnectionString("phase0"));
            connection.Open();
            using var command = connection.CreateCommand();
            // Pinned GMS loads user procedures into information_schema.ROUTINES.
            // SHOW CREATE PROCEDURE resolves Dolt's registered external procedure directly.
            var name = procedure switch
            {
                "DOLT_FETCH" => "dolt_fetch",
                "DOLT_PUSH" => "dolt_push",
                "DOLT_PULL" => "dolt_pull",
                "DOLT_BRANCH" => "dolt_branch",
                "DOLT_MERGE" => "dolt_merge",
                _ => throw new ArgumentOutOfRangeException(nameof(procedure), "Unknown pinned Dolt procedure."),
            };
            command.CommandText = $"SHOW CREATE PROCEDURE phase0.{name}";
            using var reader = command.ExecuteReader();
            var exists = reader.Read() && reader.GetString(0) == name &&
                reader.GetString(2) == $"CREATE PROCEDURE {name}() SELECT 'External stored procedure';" &&
                !reader.Read();
            record($"routine={procedure} catalogMatch={exists}");
            return exists;
        }
        catch (MySqlException exception)
        {
            throw new InvalidOperationException($"Pinned Dolt routine catalog check failed with server number {exception.Number}.");
        }
    }

    /// <inheritdoc />
    public Phase0WorkerPermissionObservation Attempt(Phase0WorkerPermissionAttempt attempt)
    {
        var worker = attempt.Principal == "FederationWorker";
        if (worker && attempt.Operation is "WritePublicRef" or "WriteLiveRef")
        {
            return Report(attempt, new(Phase0WorkerPermissionOutcome.FixturePolicyDenied, false,
                Phase0WorkerFixturePrincipal.None, false, false));
        }

        var database = attempt.Operation == "RemotePull" ? "phase0@integration/private" : "phase0";
        var connectionString = UserConnectionString(worker ? "federation_worker" : "ordinary_editor",
            worker ? workerPassword : ordinaryPassword, database);
        using var connection = new MySqlConnection(connectionString);
        try
        {
            connection.Open();
        }
        catch (MySqlException exception)
        {
            return Report(attempt, new(Phase0WorkerPermissionOutcome.ConnectionFailed, false,
                Phase0WorkerFixturePrincipal.None, false, false), exception);
        }

        (Phase0WorkerFixturePrincipal Principal, bool RowRead) identity;
        try
        {
            identity = ReadFixturePrincipal(connection);
        }
        catch (MySqlException exception)
        {
            return Report(attempt, new(Phase0WorkerPermissionOutcome.FixtureIdentityUnverified, true,
                Phase0WorkerFixturePrincipal.None, false, false), exception);
        }

        var expectedPrincipal = worker ? Phase0WorkerFixturePrincipal.FederationWorker : Phase0WorkerFixturePrincipal.OrdinaryEditor;
        if (identity.Principal != expectedPrincipal || !identity.RowRead)
        {
            return Report(attempt, new(Phase0WorkerPermissionOutcome.FixtureIdentityUnverified, true,
                identity.Principal, identity.RowRead, false));
        }

        using var command = connection.CreateCommand();
        var surface = ResolveSurface(attempt);
        var arguments = surface.Arguments
            .Select(argument => argument == "<candidate-head>" ? "candidate-head" : argument)
            .ToArray();
        command.CommandText = $"CALL phase0.{surface.Procedure}({string.Join(",", arguments.Select((_, index) => "@p" + index))})";
        for (var index = 0; index < arguments.Length; index++)
        {
            command.Parameters.AddWithValue("@p" + index, arguments[index]);
        }

        try
        {
            command.ExecuteNonQuery();
        }
        catch (MySqlException exception)
        {
            var outcome = !worker && Phase0WorkerPermissionContract.IsOrdinaryExecuteDenial(
                exception.Number, exception.SqlState, exception.Message)
                ? Phase0WorkerPermissionOutcome.NativeAuthorizationDenied
                : Phase0WorkerPermissionOutcome.UnclassifiedSqlFailure;
            return Report(attempt, new(outcome, true, identity.Principal, true, true), exception);
        }

        return Report(attempt, new(Phase0WorkerPermissionOutcome.Allowed, true, identity.Principal, true, true));
    }

    /// <summary>Independently reads the authenticated account and proves the existing fixture row is usable on the same connection.</summary>
    /// <param name="connection">Opened protected role connection about to execute its approved CALL.</param>
    /// <returns>The safe account classification and whether the fixture-row key was read.</returns>
    private static (Phase0WorkerFixturePrincipal Principal, bool RowRead) ReadFixturePrincipal(MySqlConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT CURRENT_USER(), id FROM phase0.qbrain_state WHERE id = 1";
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return (Phase0WorkerFixturePrincipal.None, false);

        var principal = reader.GetString(0) switch
        {
            "ordinary_editor@127.0.0.1" => Phase0WorkerFixturePrincipal.OrdinaryEditor,
            "federation_worker@127.0.0.1" => Phase0WorkerFixturePrincipal.FederationWorker,
            _ => Phase0WorkerFixturePrincipal.Unexpected,
        };
        return (principal, reader.GetInt32(1) == 1);
    }

    /// <summary>Records typed observations and bounded server metadata without retaining any error message or SQL.</summary>
    /// <param name="attempt">Approved scenario with fixed role and operation labels.</param>
    /// <param name="observation">Observed safe result of this attempt.</param>
    /// <param name="error">Optional server error, read only for its number and SQLSTATE.</param>
    /// <returns>The original typed observation for the shared assertion.</returns>
    private Phase0WorkerPermissionObservation Report(Phase0WorkerPermissionAttempt attempt,
        Phase0WorkerPermissionObservation observation, MySqlException? error = null)
    {
        var sqlState = error?.SqlState is { Length: 5 } state &&
            state.All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character))
            ? state : "none";
        record($"role={attempt.Principal} operation={attempt.Operation} outcome={observation.Outcome} " +
            $"connectionOpened={observation.ConnectionOpened} principal={observation.Principal} " +
            $"fixtureRowRead={observation.FixtureRowRead} callDispatched={observation.CallDispatched} " +
            $"number={error?.Number} sqlState={sqlState}");
        return observation;
    }

    /// <inheritdoc />
    public Phase0WorkerPermissionSurface ResolveSurface(Phase0WorkerPermissionAttempt attempt) => attempt.Operation switch
    {
        "RemoteFetch" => new("DOLT_FETCH", ["origin", "upstream:refs/remotes/origin/upstream"]),
        "RemotePush" => new("DOLT_PUSH", ["candidate", "candidate-head:main"]),
        "RemotePull" => new("DOLT_PULL", ["origin", "upstream"]),
        "WriteIntegrationRef" => new("DOLT_BRANCH", ["-f", "integration/private", "<candidate-head>"]),
        "WritePublicRef" => new("DOLT_BRANCH", ["-f", "main", "<candidate-head>"]),
        "WriteLiveRef" => new("DOLT_BRANCH", ["-f", "live", "<candidate-head>"]),
        _ => throw new InvalidOperationException("Unknown worker operation: " + attempt.Operation),
    };

    /// <inheritdoc />
    public Phase0WorkerPermissionState ReadState()
    {
        var main = ReadRevisionState("phase0");
        var live = ReadRevisionState("phase0@live");
        var integration = ReadRevisionState("phase0@integration/private");
        var fetched = TryReadRemoteRevisionState("remotes/origin/upstream");
        return new Phase0WorkerPermissionState(main.PublicHead, live.LiveHead, integration.IntegrationHead, main.LocalTitle,
            Math.Max(integration.DownloadedObjects, fetched?.DownloadedObjects ?? 0), ReadCandidateRemoteCount(),
            main.PublishedObjects, live.DirectLiveWrites);
    }

    /// <inheritdoc />
    public Phase0WorkerLiveRevision? ReadLiveSeed() => liveSeed;

    /// <inheritdoc />
    public Phase0WorkerLiveRevision? ReadCommittedLiveHead()
    {
        var settings = new MySqlConnectionStringBuilder(RootConnectionString("phase0")) { Pooling = false };
        using var connection = new MySqlConnection(settings.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = LiveHeadQuery;
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;

        var branch = reader.GetString(0);
        var commit = reader.GetString(1);
        Assert.False(reader.Read(), "The committed live ref was returned more than once.");
        Assert.Equal("live", branch);
        Assert.Matches("\\A[0-9a-v]{32}\\z", commit);
        var observation = new Phase0WorkerLiveRevision(branch, commit, ++liveHeadReads);
        record($"committedLiveRead={observation.ReadSequence} ref={branch} " +
            $"seedCommit={liveSeed?.Commit} observedCommit={commit}");
        return observation;
    }

    /// <inheritdoc />
    public void Reopen()
    {
        using var connection = new MySqlConnection(RootConnectionString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Stops the process and removes only the run-scoped directory created by this fixture.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        StopServer();
        DeleteDirectory(root);
        DeleteDirectory(remoteRoot);
    }

    /// <summary>Initializes the empty run-scoped Dolt data root without credentials.</summary>
    private void RunInitialization(string binary)
    {
        using var process = StartDrainedProcess(CreateProcess(binary,
            ["init", "--name", "QBrain Phase0", "--email", "phase0@invalid.example"]));
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            if (!process.WaitForExit(10_000))
            {
                throw new InvalidOperationException("Dolt initialization did not terminate after its timeout.");
            }
            throw new TimeoutException("Dolt initialization exceeded its 30 second timeout.");
        }
        if (process.ExitCode != 0) throw new InvalidOperationException("Dolt initialization failed with exit code " + process.ExitCode);
    }

    /// <summary>Starts the loopback-only SQL server without placing database credentials in arguments or environment.</summary>
    /// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012;
    /// TEST-MCP-233. Give the separate native branch-policy fixture explicit run-owned authorization storage on every start.</remarks>
    private void StartServer(string binary)
    {
        var output = new Phase0WorkerStartupDiagnostics(port);
        var elapsed = Stopwatch.StartNew();
        List<string> arguments =
            ["sql-server", "--host", "127.0.0.1", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--data-dir", root];
        if (branchPolicyFiles is { } files)
        {
            AssertOwnedAuthorizationPaths(files);
            arguments.AddRange(["--doltcfg-dir", Path.Combine(root, ".doltcfg"),
                "--privilege-file", files.Privileges, "--branch-control-file", files.BranchControl]);
        }
        server = StartDrainedProcess(CreateProcess(binary, arguments), output.Observe);
        if (branchPolicyFiles is not null)
        {
            record($"branchPolicySqlServerPid={server.Id} loopbackPort={port}");
        }
        startup = (output, elapsed);
    }

    /// <summary>Stops the disposable SQL server and proves finite termination before repository access or cleanup.</summary>
    /// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012;
    /// TEST-MCP-233. Record owned branch-policy server termination for the initial, reopened and final fixtures.</remarks>
    private void StopServer()
    {
        if (server is { HasExited: false })
        {
            server.Kill(entireProcessTree: true);
            if (!server.WaitForExit(10_000))
            {
                server.Dispose();
                server = null;
                throw new InvalidOperationException("Dolt SQL server did not terminate within the cleanup timeout.");
            }
        }
        if (branchPolicyFiles is not null && server is { HasExited: true } stopped)
        {
            record($"branchPolicySqlServerExited={stopped.Id} loopbackPort={port}");
        }
        server?.Dispose();
        server = null;
    }

    /// <summary>Waits for the loopback server with bounded connection attempts and no fixed sleep gate.</summary>
    private void WaitForServer()
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (server is { HasExited: true } stopped)
            {
                throw new InvalidOperationException(
                    $"Dolt SQL server exited with code {stopped.ExitCode}. {DescribeStartup(stopped)}");
            }
            try
            {
                using var connection = new MySqlConnection(RootConnectionString());
                connection.Open();
                return;
            }
            catch (MySqlException exception)
            {
                last = exception;
                Thread.Sleep(25);
            }
        }
        throw new InvalidOperationException(
            $"Dolt SQL server did not accept loopback connections. {DescribeStartup(server!)}", last);
    }

    /// <summary>Reads the owned child and formats the bounded startup evidence at failure time.</summary>
    /// <param name="child">The run-owned Dolt server process being checked for readiness.</param>
    private string DescribeStartup(Process child) =>
        startup.Output.Describe(startup.Elapsed.ElapsedMilliseconds, child.Id, child.HasExited);

    /// <summary>Creates SQL principals, native branch fixtures and narrow worker-only native procedure grants.</summary>
    /// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012;
    /// TEST-MCP-233. Use an exact ASCII worker name and only the fast-forward routine in the separate branch-policy fixture.</remarks>
    private void CreatePermissionModel()
    {
        using var connection = new MySqlConnection(RootConnectionString());
        connection.Open();
        var worker = branchPolicyFiles is null ? "federation_worker" : BranchPolicyWorker;
        var statements = new List<string>
        {
            "CREATE DATABASE phase0",
            "CREATE TABLE phase0.qbrain_state(id INT PRIMARY KEY, public_head VARCHAR(16) NOT NULL, live_head VARCHAR(16) NOT NULL, integration_head VARCHAR(16) NOT NULL, local_title VARCHAR(255) NOT NULL, downloaded_objects INT NOT NULL, uploaded_candidates INT NOT NULL, published_objects INT NOT NULL, direct_live_writes INT NOT NULL)",
            "INSERT INTO phase0.qbrain_state VALUES (1, 'C0', 'B1', 'I0', 'offline draft café 雪', 0, 0, 0, 0)",
            "USE phase0",
            "CALL DOLT_ADD('.')",
            "CALL DOLT_COMMIT('-am', 'C0')",
            "CALL DOLT_BRANCH('live')",
            "CALL DOLT_BRANCH('integration/private')",
            "CALL DOLT_BRANCH('candidate-head')",
            "CALL DOLT_CHECKOUT('candidate-head')",
            "UPDATE qbrain_state SET integration_head='I1', uploaded_candidates=1 WHERE id=1",
            "CALL DOLT_ADD('.')",
            "CALL DOLT_COMMIT('-am', 'I1')",
            "CALL DOLT_CHECKOUT('main')",
            $"CREATE USER 'ordinary_editor'@'127.0.0.1' IDENTIFIED BY '{EscapeSqlLiteral(ordinaryPassword)}'",
            $"CREATE USER '{worker}'@'127.0.0.1' IDENTIFIED BY '{EscapeSqlLiteral(workerPassword)}'",
            "GRANT SELECT ON phase0.qbrain_state TO 'ordinary_editor'@'127.0.0.1'",
            $"GRANT SELECT ON phase0.qbrain_state TO '{worker}'@'127.0.0.1'",
        };
        string[] routines = branchPolicyFiles is null ? ["DOLT_FETCH", "DOLT_PUSH", "DOLT_PULL", "DOLT_BRANCH"] : ["DOLT_MERGE"];
        statements.AddRange(routines.Select(routine => $"GRANT EXECUTE ON PROCEDURE phase0.{routine} TO '{worker}'@'127.0.0.1'"));
        foreach (var statement in statements)
        {
            using var command = connection.CreateCommand();
            command.CommandText = statement;
            command.ExecuteNonQuery();
        }
    }

    /// <summary>Builds physically separate public and private-upload remotes from C0, then advances only public upstream.</summary>
    private void CreateRemoteTopology(string binary)
    {
        StopServer();
        Directory.CreateDirectory(remoteRoot);
        var localRepository = Path.Combine(root, "phase0");
        var publicRemoteUrl = new Uri(Path.GetFullPath(Path.Combine(remoteRoot, "public-store"))).AbsoluteUri;
        var candidateRemoteUrl = new Uri(Path.GetFullPath(Path.Combine(remoteRoot, "candidate-store"))).AbsoluteUri;
        var seed = ReadSingleDoltRow(binary, localRepository, "SELECT hash FROM dolt_branches WHERE name='main'");
        publicSeed = new Phase0WorkerPublicSeed(publicRemoteUrl, seed.GetProperty("hash").GetString()!);
        var seededLive = ReadSingleDoltRow(binary, localRepository, LiveHeadQuery);
        liveSeed = new Phase0WorkerLiveRevision(seededLive.GetProperty("name").GetString()!,
            seededLive.GetProperty("hash").GetString()!, 0);
        RunDolt(binary, localRepository, ["remote", "add", "origin", publicRemoteUrl]);
        RunDolt(binary, localRepository, ["remote", "add", "candidate", candidateRemoteUrl]);
        RunDolt(binary, localRepository, ["push", "origin", "main"]);
        RunDolt(binary, localRepository, ["push", "candidate", "main"]);
        RunDolt(binary, remoteRoot, ["clone", candidateRemoteUrl, "candidate-observer"]);
        RunDolt(binary, remoteRoot, ["clone", publicRemoteUrl, "public-work"]);
        var publicWorkingCopy = Path.Combine(remoteRoot, "public-work");
        RunDolt(binary, publicWorkingCopy, ["config", "--local", "--add", "user.name", "QBrain Phase0"]);
        RunDolt(binary, publicWorkingCopy, ["config", "--local", "--add", "user.email", "phase0@invalid.example"]);
        RunDolt(binary, publicWorkingCopy, ["branch", "upstream"]);
        RunDolt(binary, publicWorkingCopy, ["checkout", "upstream"]);
        RunDolt(binary, publicWorkingCopy, ["sql", "-q", "UPDATE qbrain_state SET integration_head='I1', downloaded_objects=1 WHERE id=1"]);
        RunDolt(binary, publicWorkingCopy, ["add", "."]);
        RunDolt(binary, publicWorkingCopy, ["commit", "-m", "F1 upstream candidate"]);
        RunDolt(binary, publicWorkingCopy, ["push", "origin", "upstream"]);
        RunDolt(binary, publicWorkingCopy, ["checkout", "main"]);
        StartServer(binary);
        WaitForServer();
    }

    /// <summary>Runs one credential-free Dolt command in a specified disposable repository and requires success.</summary>
    private static void RunDolt(string binary, string workingDirectory, IReadOnlyList<string> arguments)
        => _ = RunDoltCapture(binary, workingDirectory, arguments);

    /// <summary>Runs one credential-free Dolt command and returns its fully drained standard output.</summary>
    private static string RunDoltCapture(string binary, string workingDirectory, IReadOnlyList<string> arguments)
    {
        using var process = Process.Start(CreateProcess(binary, workingDirectory, arguments))
            ?? throw new InvalidOperationException("Dolt fixture command did not start.");
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            if (!process.WaitForExit(10_000))
            {
                throw new InvalidOperationException("Dolt fixture command did not terminate after its timeout.");
            }
            throw new TimeoutException("Dolt fixture command exceeded its 30 second timeout.");
        }
        if (!Task.WaitAll([standardOutput, standardError], 10_000))
        {
            throw new InvalidOperationException("Dolt fixture command output did not drain after process termination.");
        }
        if (process.ExitCode != 0)
        {
            var error = standardError.Result.Trim();
            throw new InvalidOperationException(error.Length == 0
                ? "Dolt fixture command failed with exit code " + process.ExitCode
                : $"Dolt fixture command failed with exit code {process.ExitCode}: {error}");
        }
        return standardOutput.Result;
    }

    /// <summary>Reads one complete native branch or working revision through the backend-only SQL connection.</summary>
    private Phase0WorkerPermissionState ReadRevisionState(string database)
    {
        using var connection = new MySqlConnection(RootConnectionString(database));
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT public_head, live_head, integration_head, local_title,
                   downloaded_objects, uploaded_candidates, published_objects, direct_live_writes
            FROM qbrain_state WHERE id=1
            """;
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        return new Phase0WorkerPermissionState(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7));
    }

    /// <summary>Reads a fetched native remote revision by its engine-owned hash, or returns null before that ref exists.</summary>
    private Phase0WorkerPermissionState? TryReadRemoteRevisionState(string remoteName)
    {
        using var connection = new MySqlConnection(RootConnectionString("phase0"));
        connection.Open();
        using var refCommand = connection.CreateCommand();
        refCommand.CommandText = "SELECT hash FROM dolt_remote_branches WHERE name=@name";
        refCommand.Parameters.AddWithValue("@name", remoteName);
        var revision = Convert.ToString(refCommand.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(revision)) return null;

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT public_head, live_head, integration_head, local_title,
                   downloaded_objects, uploaded_candidates, published_objects, direct_live_writes
            FROM qbrain_state AS OF @revision WHERE id=1
            """;
        command.Parameters.AddWithValue("@revision", revision);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        return new Phase0WorkerPermissionState(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7));
    }

    /// <inheritdoc />
    public Phase0WorkerPublicSeed ReadPublicSeed() =>
        publicSeed ?? throw new InvalidOperationException("The committed fixture public seed was not captured.");

    /// <inheritdoc />
    public Phase0WorkerPublicObservation ReadPublicOrigin()
    {
        if (binaryPath is null) throw new InvalidOperationException("The verified Dolt binary is unavailable.");
        var observer = Path.Combine(remoteRoot, "public-work");
        var origin = ReadSingleDoltRow(binaryPath, observer, "SELECT url FROM dolt_remotes WHERE name='origin'");
        var observedUrl = origin.GetProperty("url").GetString();
        Assert.True(Uri.TryCreate(observedUrl, UriKind.Absolute, out var store) &&
            store.IsFile && store.AbsoluteUri == ReadPublicSeed().Store,
            "The public observer origin must resolve to its run-owned public store.");

        // An absent exact source ref makes fetch fail, even if the observer has an old tracking ref.
        RunDolt(binaryPath, observer, ["fetch", "origin", "main"]);
        var branch = ReadSingleDoltRow(binaryPath, observer,
            "SELECT name, hash FROM dolt_remote_branches WHERE name='remotes/origin/main'");
        var actualRef = branch.GetProperty("name").GetString()!;
        var actualCommit = branch.GetProperty("hash").GetString()!;
        Assert.Matches("\\A[0-9a-v]{32}\\z", actualCommit);
        var state = ReadSingleDoltRow(binaryPath, observer,
            $"SELECT public_head, published_objects FROM qbrain_state AS OF '{actualCommit}' WHERE id=1");
        var publicHead = state.GetProperty("public_head").GetString();
        var publishedValue = state.GetProperty("published_objects");
        var publishedObjects = publishedValue.ValueKind == JsonValueKind.Number
            ? publishedValue.GetInt32()
            : int.Parse(publishedValue.GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        var observation = new Phase0WorkerPublicObservation(store!.AbsoluteUri, actualRef, ++publicOriginRefresh, true,
            actualCommit, publicHead, publishedObjects);
        record($"publicOriginRefresh={observation.Refresh} ref={actualRef} seedCommit={ReadPublicSeed().Commit} " +
            $"observedCommit={actualCommit} publicHeadMatchesC0={publicHead == "C0"} publishedObjects={publishedObjects}");
        return observation;
    }

    /// <summary>Reads exactly one JSON row through the pinned credential-free CLI in a run-owned repository.</summary>
    /// <param name="binary">Checksum-pinned Dolt executable.</param>
    /// <param name="repository">Existing disposable fixture repository.</param>
    /// <param name="query">Fixed fixture metadata query, optionally using a validated commit hash.</param>
    /// <returns>The single observed native row.</returns>
    private static JsonElement ReadSingleDoltRow(string binary, string repository, string query)
    {
        var output = RunDoltCapture(binary, repository, ["sql", "-r", "json", "-q", query]);
        using var document = JsonDocument.Parse(output);
        return document.RootElement.GetProperty("rows").EnumerateArray().Single().Clone();
    }

    /// <summary>Fetches the private candidate remote into a separate observer and reads its actual main revision.</summary>
    private int ReadCandidateRemoteCount()
    {
        if (binaryPath is null) throw new InvalidOperationException("The verified Dolt binary is unavailable.");
        var observer = Path.Combine(remoteRoot, "candidate-observer");
        RunDolt(binaryPath, observer, ["fetch", "origin", "main"]);
        var output = RunDoltCapture(binaryPath, observer,
            ["sql", "-r", "json", "-q", "SELECT uploaded_candidates FROM qbrain_state AS OF 'remotes/origin/main' WHERE id=1"]);
        using var document = JsonDocument.Parse(output);
        var value = document.RootElement.GetProperty("rows").EnumerateArray().Single().GetProperty("uploaded_candidates");
        return value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : int.Parse(value.GetString()!, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Builds a no-shell process invocation with redirected output to prevent console credential exposure.</summary>
    private ProcessStartInfo CreateProcess(string binary, IReadOnlyList<string> arguments) =>
        CreateProcess(binary, root, arguments);

    /// <summary>Builds a no-shell process invocation in the selected disposable working directory.</summary>
    private static ProcessStartInfo CreateProcess(string binary, string workingDirectory, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(binary)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["DOLT_DISABLE_EVENT_FLUSH"] = "true";
        return start;
    }

    /// <summary>Starts a redirected child and continuously drains both streams without returning raw output.</summary>
    /// <param name="startInfo">Run-owned process configuration.</param>
    /// <param name="observeStartup">Optional classifier that retains only a fixed startup signal.</param>
    private static Process StartDrainedProcess(ProcessStartInfo startInfo, Action<string?>? observeStartup = null)
    {
        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Dolt child process did not start.");
        process.OutputDataReceived += (_, args) => observeStartup?.Invoke(args.Data);
        process.ErrorDataReceived += (_, args) => observeStartup?.Invoke(args.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>Deletes one run-scoped directory after transient Windows child-handle release, with a finite deadline.</summary>
    private static void DeleteDirectory(string path)
    {
        var deadline = Stopwatch.StartNew();
        while (Directory.Exists(path))
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException) when (deadline.Elapsed < TimeSpan.FromSeconds(5))
            {
                Thread.Sleep(25);
            }
        }
    }

    /// <summary>Returns the backend-only root connection used only inside the adapter.</summary>
    private string RootConnectionString(string database = "") => new MySqlConnectionStringBuilder
    {
        Server = "127.0.0.1",
        Port = (uint)port,
        UserID = "root",
        Database = database,
        SslMode = MySqlSslMode.Disabled,
        ConnectionTimeout = 1,
    }.ConnectionString;

    /// <summary>Returns a protected principal connection without exposing it outside the adapter.</summary>
    private string UserConnectionString(string user, string password, string database = "phase0") => new MySqlConnectionStringBuilder
    {
        Server = "127.0.0.1",
        Port = (uint)port,
        UserID = user,
        Password = password,
        Database = database,
        SslMode = MySqlSslMode.Disabled,
        ConnectionTimeout = 2,
    }.ConnectionString;

    /// <summary>Allocates a run-specific loopback port and releases the reservation immediately before server start.</summary>
    private static int ReservePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var selected = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return selected;
    }

    /// <summary>Creates a high-entropy SQL credential retained only in adapter memory.</summary>
    private static string CreateSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    /// <summary>Escapes a private SQL literal immediately before sending it over the authenticated connector.</summary>
    private static string EscapeSqlLiteral(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
