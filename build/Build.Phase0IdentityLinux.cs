using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Nuke.Common;
using Serilog;

partial class Build
{
    private const string Phase0EnrollmentVariable = "McpPhase0DisposableTests";
    private Phase0IdentityLinuxLane? phase0IdentityLane;
    private string? priorPhase0SqlConnection;
    private string? priorPhase0Enrollment;

    /// <summary>Schedules the unchanged Task 005 TestGroups target in the same Nuke engine after SQL Server setup.</summary>
    /// <remarks>
    /// 2026-11-24, TASK-FEDPH0-005; FR-MCP-185 ac-RevokedNodeCannotPublish and ac-LocalAppUserCannotPush;
    /// TR-MCP-FEDERATION-012; TEST-MCP-233: provision one isolated SQL Server and avoid the Nuke log collision in C010.
    /// 2026-11-26, TASK-FEDPH0-008; FR-MCP-186 ac-RealHostAcceptanceMatrix; TR-MCP-FEDERATION-013; TEST-MCP-234:
    /// retain explicit enrollment of the disposable Phase 0 classes in this dedicated target.
    /// </remarks>
    public Target TestPhase0IdentityLinux => _ => _
        .Description("Run the two Task 005 native classes with digest-pinned disposable SQL Server on Linux")
        .Before(TestGroups)
        .Triggers(TestGroups)
        .Requires(() => !Continue)
        .Requires(() => TestGroupSpecs.Length == 1 && TestGroupSpecs[0] == Phase0IdentityLinuxLane.TestGroupsSpecification)
        .Executes(() =>
        {
            if (!OperatingSystem.IsLinux())
                throw new PlatformNotSupportedException("The Task 005 SQL Server container lane requires Linux.");

            TestGroupExecution.RequireRunId(TestRunId);
            var owner = Guid.NewGuid().ToString("N");
            var password = "Test-A9!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            Log.Information("Task005 SQL Server owner {Owner} image {Image}", owner, Phase0IdentityLinuxLane.Image);
            phase0IdentityLane = new Phase0IdentityLinuxLane(
                command => Phase0IdentityLinuxLane.RunProcess(command, RootDirectory),
                Thread.Sleep,
                message => Log.Information("{Task005Lifecycle}", message));
            priorPhase0SqlConnection = Environment.GetEnvironmentVariable(ProviderTestNames.SqlServerVariable);
            priorPhase0Enrollment = Environment.GetEnvironmentVariable(Phase0EnrollmentVariable);
            var connection = phase0IdentityLane.Begin(owner, password);
            Environment.SetEnvironmentVariable(ProviderTestNames.SqlServerVariable, connection);
            Environment.SetEnvironmentVariable(Phase0EnrollmentVariable, "true");
        });

    /// <summary>Removes the run-owned fixture and restores the previous process overrides after success or failure.</summary>
    /// <remarks>2026-11-24, TASK-FEDPH0-005; FR-MCP-185; TR-MCP-FEDERATION-012; TEST-MCP-233: Nuke 9.0.4 assured cleanup.
    /// 2026-11-26, TASK-FEDPH0-008; FR-MCP-186 ac-RealHostAcceptanceMatrix; TR-MCP-FEDERATION-013; TEST-MCP-234:
    /// restore the prior Phase 0 enrollment override in the same cleanup.</remarks>
    public Target CleanupPhase0IdentityLinux => _ => _
        .TriggeredBy(TestPhase0IdentityLinux)
        .After(TestGroups)
        .AssuredAfterFailure()
        .Unlisted()
        .Executes(() =>
        {
            if (phase0IdentityLane is null)
                return;

            try
            {
                phase0IdentityLane.Stop();
            }
            finally
            {
                Environment.SetEnvironmentVariable(ProviderTestNames.SqlServerVariable, priorPhase0SqlConnection);
                Environment.SetEnvironmentVariable(Phase0EnrollmentVariable, priorPhase0Enrollment);
            }
        });
}

/// <summary>Owns the scriptable boundary and cleanup of the B5 Linux SQL Server container.</summary>
/// <remarks>
/// 2026-11-24, TASK-FEDPH0-005; FR-MCP-185 ac-RevokedNodeCannotPublish and ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: run the approved mock-proven lifecycle without shared providers.
/// </remarks>
/// <param name="run">Executes one bounded Docker process with structured arguments and environment.</param>
/// <param name="delay">Waits between unsuccessful readiness probes.</param>
/// <param name="observe">Receives credential-free lifecycle milestones.</param>
internal sealed class Phase0IdentityLinuxLane(
    Func<Phase0IdentityLinuxLane.Command, Phase0IdentityLinuxLane.Result> run,
    Action<TimeSpan> delay,
    Action<string> observe)
{
    /// <summary>Task 001 B1's confirmed LAB image pull, retained in t001-lab-20261119T143347/native/linux/host.json.</summary>
    internal const string Image = "mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04@sha256:05644dad1266ca3d445d1e8f6d2ebb9a6a03df9a39376e0f7b48917356dca9d9";
    /// <summary>The two existing Task 005 native test classes, scoped to their owning project.</summary>
    internal const string TestGroupsSpecification = "QBrainAi.Support.Mcp.EnvironmentIntegrationTests:Phase0IdentityNativeBindingTests,Phase0WorkerPermissionNativeBindingTests";
    private const string PasswordVariable = "MSSQL_SA_PASSWORD";
    private const string ProbePasswordVariable = "SQLCMDPASSWORD";
    private const string LabelKey = "qbrain.phase0.identity.run";
    private const string LoopbackPrefix = "127.0.0.1:";
    private const int ProbeAttempts = 30;
    private string? runOwner;
    private string? containerId;

    /// <summary>Starts the SQL Server and proves authenticated readiness before returning its connection.</summary>
    /// <param name="owner">Unique run-owner token generated by Nuke.</param>
    /// <param name="password">Ephemeral SQL Server password kept in process environments.</param>
    /// <returns>The generated run-only connection string.</returns>
    internal string Begin(string owner, string password)
    {
        if (runOwner is not null)
            throw new InvalidOperationException("Task005 SQL Server setup already owns a run.");

        runOwner = owner;
        var create = Docker(["container", "create", "--pull", "never", "--name", "qbrain-phase0-b5-" + owner,
            "--label", LabelKey + "=" + owner, "--publish", "127.0.0.1::1433", "--env", "ACCEPT_EULA=Y",
            "--env", "MSSQL_PID=Developer", "--env", PasswordVariable, Image], PasswordVariable, password);
        RequireSuccess(create, "create disposable SQL Server");
        var reportedId = create.Stdout.Trim();
        if (!IsContainerId(reportedId))
            throw new InvalidOperationException("Docker did not return one full Task005 container ID.");
        containerId = reportedId;

        RequireSuccess(Docker(["container", "start", containerId]), "start disposable SQL Server");
        var portResult = Docker(["container", "port", containerId, "1433/tcp"]);
        RequireSuccess(portResult, "read disposable SQL Server port");
        var endpoint = portResult.Stdout.Trim();
        if (!endpoint.StartsWith(LoopbackPrefix, StringComparison.Ordinal) ||
            !int.TryParse(endpoint.AsSpan(LoopbackPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535)
            throw new InvalidOperationException("Docker did not report one IPv4 loopback SQL Server endpoint.");

        AwaitSqlReadiness(containerId, password);
        observe($"Task005 SQL Server authenticated readiness: owner={owner} container={containerId} loopback-port={port}");
        return BuildConnection(port, password);
    }

    /// <summary>Releases exactly the acquired container, including after an incomplete setup.</summary>
    internal void Stop()
    {
        var owner = runOwner;
        if (owner is null)
            return;

        RemoveOwnedContainer(LabelKey + "=" + owner, containerId);
        runOwner = null;
        containerId = null;
        observe($"Task005 SQL Server cleanup verified: owner={owner} remaining=0");
    }

    /// <summary>Requires an authenticated SQL response and bounds both retries and request duration.</summary>
    private void AwaitSqlReadiness(string id, string password)
    {
        for (var attempt = 1; attempt <= ProbeAttempts; attempt++)
        {
            var probe = Docker(["container", "exec", "--env", ProbePasswordVariable, id,
                "/opt/mssql-tools18/bin/sqlcmd", "-S", "localhost", "-U", "sa", "-C", "-b", "-l", "3",
                "-h", "-1", "-W", "-Q", "SET NOCOUNT ON; SELECT 1"], ProbePasswordVariable, password);
            if (probe.ExitCode == 0 && probe.Stdout.Trim() == "1")
                return;
            if (attempt < ProbeAttempts)
                delay(TimeSpan.FromSeconds(1));
        }

        throw new InvalidOperationException("Task005 SQL Server did not return authenticated readiness within 30 attempts.");
    }

    /// <summary>Creates the SQL Server override scoped to the allocated local endpoint.</summary>
    private static string BuildConnection(int port, string password) => new DbConnectionStringBuilder
    {
        ["Data Source"] = "127.0.0.1," + port.ToString(CultureInfo.InvariantCulture),
        ["User ID"] = "sa",
        ["Password"] = password,
        ["Encrypt"] = true,
        ["TrustServerCertificate"] = true,
        ["Connect Timeout"] = 120
    }.ConnectionString;

    /// <summary>Removes only one confirmed owner-labeled ID and re-queries ownership afterwards.</summary>
    private void RemoveOwnedContainer(string label, string? expectedId)
    {
        var matches = FindOwnedContainers(label);
        if (matches.Length == 0)
            return;
        if (matches.Length != 1 || !IsContainerId(matches[0]) ||
            (expectedId is not null && !string.Equals(expectedId, matches[0], StringComparison.Ordinal)))
            throw new InvalidOperationException("Task005 SQL Server ownership readback was ambiguous; no container was removed.");

        var remove = Docker(["container", "rm", "--force", "--volumes", matches[0]]);
        var remaining = FindOwnedContainers(label);
        RequireSuccess(remove, "remove disposable SQL Server");
        if (remaining.Length != 0)
            throw new InvalidOperationException("Task005 SQL Server container still exists after cleanup.");
    }

    /// <summary>Queries the full IDs associated with the exact run ownership label.</summary>
    private string[] FindOwnedContainers(string label)
    {
        var list = Docker(["container", "ls", "--all", "--quiet", "--no-trunc", "--filter", "label=" + label]);
        RequireSuccess(list, "verify Task005 container ownership");
        return list.Stdout.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Restricts ownership-sensitive operations to full Docker container IDs.</summary>
    private static bool IsContainerId(string value) =>
        value.Length == 64 && value.All(char.IsAsciiHexDigitLower);

    /// <summary>Builds one local Docker client call with an optional process-only credential.</summary>
    private Result Docker(string[] words, string? name = null, string? value = null) =>
        run(new Command("docker", ["--host", "unix:///var/run/docker.sock", .. words],
            name is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [name] = value! }));

    /// <summary>Produces a bounded diagnostic without exposing process arguments, environment, or Docker output.</summary>
    private static void RequireSuccess(Result result, string stage)
    {
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Could not {stage} (exit {result.ExitCode}).");
    }

    /// <summary>Executes one bounded local Docker child and keeps raw diagnostics out of emitted logs.</summary>
    internal static Result RunProcess(Command command, string rootDirectory)
    {
        var info = new ProcessStartInfo(command.File)
        {
            WorkingDirectory = rootDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in command.Args)
            info.ArgumentList.Add(argument);
        foreach (var inherited in new[] { "DOCKER_CONTEXT", "DOCKER_HOST", "DOCKER_TLS_VERIFY", "DOCKER_CERT_PATH" })
            info.Environment.Remove(inherited);
        foreach (var (name, value) in command.Variables)
            info.Environment[name] = value;

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Task005 Docker process did not start.");
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult();
            Task.WhenAll(stdout, stderr).WaitAsync(deadline.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            throw new TimeoutException("Task005 Docker process exceeded its deadline.");
        }

        return new Result(process.ExitCode, stdout.GetAwaiter().GetResult());
    }

    /// <summary>Structured Docker invocation, keeping credentials outside argument strings.</summary>
    internal sealed record Command(string File, string[] Args, IReadOnlyDictionary<string, string> Variables);

    /// <summary>Docker exit status and stdout for parsing IDs, endpoint, and SQL readiness.</summary>
    internal sealed record Result(int ExitCode, string Stdout);
}
