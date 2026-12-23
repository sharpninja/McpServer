using System.Text.RegularExpressions;
using Nuke.Common;
using Serilog;

partial class Build
{
    [Parameter("Exact staged Docker image ID authorized for the first Linux container deployment")]
    readonly string FederationContainerImageId = string.Empty;

    [Parameter("Existing protected runtime environment file for the Linux container")]
    readonly string FederationContainerEnvironmentFile = string.Empty;

    [Parameter("Existing persistent Linux directory to mount at /data")]
    readonly string FederationContainerDataDirectory = string.Empty;

    [Parameter("Existing Linux workspace root to mount at its registered absolute path")]
    readonly string FederationContainerWorkspaceDirectory = string.Empty;

    /// <summary>Replaces the running native Linux host with the verified combined container.</summary>
    /// <remarks>2026-12-23, TASK-FEDCUT-001, FR-MCP-186 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch, TEST-MCP-234.
    /// Requires explicit image, persistent storage, protected configuration, and current federation maintenance admission.</remarks>
    public Target DeployFederationContainer => _ => _
        .Description("Perform the first native-to-container QBrain and Dolt deployment on Linux")
        .Requires(() => OperatingSystem.IsLinux())
        .Executes(DeployFirstFederationContainer);

    /// <summary>Stages an inactive replacement, fences the existing service, and restores it on failed activation.</summary>
    private void DeployFirstFederationContainer()
    {
        const string containerName = "qbrain-ai";
        const string binaryPath = "/app/QBrainAi.Support.Mcp";
        var imageId = FederationContainerImageId;
        if (!Regex.IsMatch(imageId, @"\Asha256:[a-f0-9]{64}\z") ||
            DockerContainerCommand("image", "inspect", "--format", "{{.Id}}", imageId) != imageId)
            throw new InvalidOperationException("An exact existing staged image ID is required.");

        var environmentFile = RequireContainerMountSource(FederationContainerEnvironmentFile, directory: false);
        var dataDirectory = RequireContainerMountSource(FederationContainerDataDirectory, directory: true);
        var workspaceDirectory = RequireContainerMountSource(FederationContainerWorkspaceDirectory, directory: true);
        var settings = RequireContainerMountSource(Path.Combine(InstallPath, "appsettings.yaml"), directory: false);
        if (LinuxServiceHelper.RunCommand("systemctl", ["is-active", "--quiet", ServiceName]).ExitCode != 0 ||
            LinuxServiceHelper.RunCommand("systemctl", ["is-enabled", "--quiet", ServiceName]).ExitCode != 0)
            throw new InvalidOperationException("The first container deployment requires an active, enabled native predecessor.");
        if (DockerContainerCommand("ps", "-aq", "--filter", $"name=^/{containerName}$").Length != 0)
            throw new InvalidOperationException("The replacement container name already exists.");

        var scratch = Directory.CreateTempSubdirectory("qbrain-container-binary-");
        string? candidate = null;
        var nativeStopped = false;
        var nativeDisabled = false;
        try
        {
            var extraction = DockerContainerCommand("create", imageId);
            var binary = Path.Combine(scratch.FullName, "QBrainAi.Support.Mcp");
            try
            {
                DockerContainerCommand("cp", $"{extraction}:{binaryPath}", binary);
            }
            finally
            {
                DockerContainerCommand("rm", extraction);
            }

            using var maintenance = FederationDeploymentMaintenance.Begin(
                InstallPath, binary, Port, FederationMaintenanceRequestFile, reserve: false);
            RequireLinuxUpdateElevation();
            maintenance.Reserve();

            candidate = DockerContainerCommand(
                "create", "--init", "--name", containerName, "--stop-timeout", "30",
                "--env-file", environmentFile,
                "--add-host", "host.docker.internal:host-gateway",
                "--publish", $"{Port}:7147",
                "--mount", $"type=bind,source={dataDirectory},target=/data",
                "--mount", $"type=bind,source={workspaceDirectory},target={workspaceDirectory}",
                "--env", $"Mcp__RepoRoot={workspaceDirectory}",
                "--mount", $"type=bind,source={settings},target=/run/qbrain-config/appsettings.yaml,readonly",
                imageId);

            RunContainerServiceCommand("stop", ServiceName);
            nativeStopped = true;
            DockerContainerCommand("start", candidate);
            WaitForFederationContainerHealth(candidate);
            if (!WindowsServiceHelper.CheckHealth(Port, attempts: 1).Healthy)
                throw new InvalidOperationException("The published QBrain health route is unreachable.");
            DockerContainerCommand("exec", candidate, "/usr/share/powershell/pwsh", "-NoProfile", "-NonInteractive",
                "-File", "/app/container/Test-QBrainContainerWorkspace.ps1");
            RunContainerServiceCommand("disable", ServiceName);
            nativeDisabled = true;
            DockerContainerCommand("update", "--restart", "unless-stopped", candidate);
            maintenance.Complete();
            Log.Information("Combined container {ContainerId} verified from image {ImageId}", candidate, imageId);
        }
        catch (Exception deploymentError)
        {
            var failures = new List<Exception> { deploymentError };
            if (candidate is not null)
                TryContainerRollback(() => DockerContainerCommand("rm", "--force", candidate), failures);
            if (nativeDisabled)
                TryContainerRollback(() => RunContainerServiceCommand("enable", ServiceName), failures);
            if (nativeStopped)
                TryContainerRollback(() => RunContainerServiceCommand("start", ServiceName), failures);
            if (failures.Count > 1)
                throw new AggregateException("Container deployment and native recovery both reported failures.", failures);
            throw;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    /// <summary>Rejects missing or ambiguous filesystem inputs before creating the replacement.</summary>
    private static string RequireContainerMountSource(string path, bool directory)
    {
        if (!Path.IsPathFullyQualified(path) || path.IndexOfAny([',', '\n', '\r']) >= 0 ||
            !(directory ? Directory.Exists(path) : File.Exists(path)))
            throw new InvalidOperationException("A container mount source must be an existing, unambiguous absolute path.");
        return Path.GetFullPath(path);
    }

    /// <summary>Waits for the image's combined Dolt and QBrain health check to succeed.</summary>
    private static void WaitForFederationContainerHealth(string candidate)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromMinutes(5))
        {
            var state = DockerContainerCommand(
                "inspect", "--format", "{{.State.Status}} {{.State.Health.Status}}", candidate);
            if (state == "running healthy")
                return;
            if (!state.StartsWith("running ", StringComparison.Ordinal) || state == "running unhealthy")
                throw new InvalidOperationException("The combined container failed its startup health check.");
            Thread.Sleep(TimeSpan.FromSeconds(2));
        }
        throw new InvalidOperationException("The combined container did not start before the health deadline.");
    }

    /// <summary>Preserves the original deployment error while attempting each independent recovery action.</summary>
    private static void TryContainerRollback(Action action, List<Exception> failures)
    {
        try { action(); }
        catch (Exception error) { failures.Add(error); }
    }

    /// <summary>Invokes Docker with separate arguments and does not emit protected runtime configuration.</summary>
    private static string DockerContainerCommand(params string[] arguments)
    {
        var result = LinuxServiceHelper.RunCommand("docker", arguments);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Docker {arguments[0]} failed with exit code {result.ExitCode}.");
        return result.StandardOutput.Trim();
    }

    /// <summary>Changes the existing service only through the deployment target-owned lifecycle.</summary>
    private static void RunContainerServiceCommand(string verb, string service)
    {
        var result = LinuxServiceHelper.RunCommand("systemctl", [verb, service]);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Native service {verb} failed with exit code {result.ExitCode}.");
    }
}
