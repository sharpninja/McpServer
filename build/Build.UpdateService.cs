using Nuke.Common;
using Nuke.Common.Tooling;
using Nuke.Common.Tools.DotNet;
using Serilog;
using static Nuke.Common.Tools.DotNet.DotNetTasks;

#pragma warning disable CA1416 // Windows APIs are reached only after the platform dispatch.

partial class Build
{
    const string DefaultServiceName = "QBrainAi";
    const string DefaultInstallPath = @"C:\ProgramData\QBrainAi";
    const int DefaultPort = 7147;
    const string MainExeName = "QBrainAi.Support.Mcp.exe";
    const string LauncherExeName = "QBrainAi.Launcher.exe";

    [Parameter("Service name (Windows: QBrainAi; Linux: mcpserver.service)")]
    readonly string ServiceName = ServiceUpdatePlatform.ParameterDefaults(OperatingSystem.IsLinux()).DefaultServiceName;

    [Parameter("Service installation directory (Windows: C:\\ProgramData\\QBrainAi; Linux: /opt/mcpserver/app)")]
    readonly string InstallPath = ServiceUpdatePlatform.ParameterDefaults(OperatingSystem.IsLinux()).DefaultInstallPath;

    [Parameter("Linux retained configuration/data archive directory (default: /var/backups/mcpserver)")]
    readonly string LinuxBackupRoot = "/var/backups/mcpserver";

    [Parameter("HTTP port for the service (default: 7147)")]
    readonly int Port = DefaultPort;

    [Parameter("Skip build — use existing publish output from --publish-source")]
    readonly bool SkipBuild = false;

    [Parameter("Skip GitVersion.yml patch version bump")]
    readonly bool SkipVersionBump = false;

    [Parameter("Path to pre-built publish output (used with --skip-build)")]
    readonly string PublishSource = string.Empty;

    [Parameter("Operator-attested federation replacement request file")]
    readonly string FederationMaintenanceRequestFile = string.Empty;

    /// <summary>
    /// FR-MCP-SERVICEUPDATE-001: update the MCP Windows or Linux service while preserving live configuration and file data.
    /// Requires elevation (Administrator). Invoke via: sudo --chdir . pwsh -NoProfile -ExecutionPolicy Bypass -File ./build.ps1 UpdateService
    /// </summary>
    /// <remarks>
    /// 2026-11-10, TR-MCP-SERVICEUPDATE-001 ready-to-run-publish and TEST-MCP-SERVICEUPDATE-001
    /// ready-to-run-publish: the Windows and Linux RID-specific server publishes now enable ReadyToRun; the launcher
    /// publish remains unchanged because it is not the service executable.
    /// 2026-12-21: TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch and ac-Phase8DirtyDraftRefusedBeforeBinarySwap.
    /// With prebuilt output, run the shared read-only federation checks before stage or installation changes, then require elevation before reservation.
    /// </remarks>
    public Target UpdateService => _ => _
        .Description("Update the Windows or Linux service, preserving live configuration and data")
        .Executes(() =>
        {
            var platform = ServiceUpdatePlatform.Current;
            if (!platform.IsWindows)
            {
                UpdateLinuxService(platform);
                return;
            }
            var installIdentity = ServiceUpdatePlatform.ResolveExistingWindowsInstall(
                ServiceName,
                InstallPath,
                WindowsServiceHelper.ServiceExists("QBrainAi"),
                WindowsServiceHelper.ServiceExists("McpServer"),
                Directory.Exists(@"C:\ProgramData\QBrainAi"),
                Directory.Exists(@"C:\ProgramData\McpServer"));
            var serviceName = installIdentity.ServiceName;
            var installPath = installIdentity.InstallPath;
            var mainExeName = installIdentity.ExecutableName;
            var serviceProcessName = WindowsServiceHelper.SelectStopProcessName(serviceName);
            var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");
            var backupDir = Path.Combine(Path.GetTempPath(), $"QBrainAi-update-backup-{timestamp}");
            var archiveDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "QBrainAi-Backups");
            var archivePath = Path.Combine(archiveDir, $"QBrainAi-backup-{timestamp}.zip");

            var stagedDirectory = SkipBuild ? RequireWindowsPublishSource() : null;
            using var stagedMaintenance = stagedDirectory is null ? null : FederationDeploymentMaintenance.Begin(
                installPath, Path.Combine(stagedDirectory, mainExeName), Port, FederationMaintenanceRequestFile,
                reserve: false);
            WindowsServiceHelper.AssertElevated();

            // Step 1: Version bump (conditional)
            if (!SkipBuild && !SkipVersionBump)
            {
                Log.Information(">> 0/{Total}  Bumping GitVersion next-version patch ...", 8);
                var gitVersionPath = RootDirectory / "GitVersion.yml";
                var content = File.ReadAllText(gitVersionPath);
                var result = GitVersionBumper.BumpPatch(content)
                    ?? throw new InvalidOperationException("Could not parse next-version from GitVersion.yml.");
                File.WriteAllText(gitVersionPath, result.NewContent);
                Log.Information("  {Old} -> {New}", result.OldVersion, result.NewVersion);
                ProcessTasks.StartProcess("git", $"-C \"{RootDirectory}\" add GitVersion.yml")
                    .AssertZeroExitCode();
            }

            var deploymentVersion = ResolveNuGetPackageVersion(PackageVersion, RootDirectory / "GitVersion.yml");
            Log.Information("  Deployment version: {Version}", deploymentVersion);

            // Step 2: Publish and validate the complete stage before stopping the service
            Log.Information(">> 1/{Total}  Publishing new build ...", 9);
            string stageDir;

            if (stagedDirectory is not null)
            {
                stageDir = stagedDirectory;
            }
            else
            {
                stageDir = Path.Combine(Path.GetTempPath(), "QBrainAi-publish-stage");
                if (Directory.Exists(stageDir))
                    Directory.Delete(stageDir, true);

                // Publish main server
                var project = SourceDirectory / "QBrainAi.Support.Mcp" / "QBrainAi.Support.Mcp.csproj";
                DotNetPublish(_ => _
                    .SetProject(project)
                    .SetConfiguration("Release")
                    .EnableSelfContained()
                    .SetRuntime("win-x64")
                    .SetProperty("PublishSingleFile", "true")
                    .SetProperty("PublishReadyToRun", "true")
                    .SetProperty("IncludeNativeLibrariesForSelfExtract", "true")
                    .SetProperty("PackageVersion", deploymentVersion)
                    .SetProperty("Version", deploymentVersion)
                    .SetProperty("InformationalVersion", deploymentVersion)
                    .SetOutput(stageDir));

                // Publish launcher sidecar
                var launcherProject = SourceDirectory / "QBrainAi.Launcher" / "QBrainAi.Launcher.csproj";
                if (File.Exists(launcherProject))
                {
                    var launcherStage = Path.Combine(Path.GetTempPath(), "QBrainAi-launcher-stage");
                    if (Directory.Exists(launcherStage))
                        Directory.Delete(launcherStage, true);

                    DotNetPublish(_ => _
                        .SetProject(launcherProject)
                        .SetConfiguration("Release")
                        .EnableSelfContained()
                        .SetRuntime("win-x64")
                        .SetProperty("PublishSingleFile", "true")
                        .SetProperty("IncludeNativeLibrariesForSelfExtract", "true")
                        .SetProperty("PackageVersion", deploymentVersion)
                        .SetProperty("Version", deploymentVersion)
                        .SetProperty("InformationalVersion", deploymentVersion)
                        .SetOutput(launcherStage));

                    var launcherExe = Path.Combine(launcherStage, LauncherExeName);
                    if (File.Exists(launcherExe))
                        File.Copy(launcherExe, Path.Combine(stageDir, LauncherExeName), true);

                    Directory.Delete(launcherStage, true);
                }
            }
            var baselineConfigPath = (SourceDirectory / "QBrainAi.Support.Mcp" / "appsettings.yaml").ToString();
            var stagedConfigPath = WindowsServiceHelper.EnsureBaselineConfiguration(stageDir, baselineConfigPath);
            Log.Information("  Staged baseline configuration: {Path}", stagedConfigPath);

            using var builtMaintenance = stagedMaintenance is not null ? null : FederationDeploymentMaintenance.Begin(
                installPath, Path.Combine(stageDir, mainExeName), Port, FederationMaintenanceRequestFile);
            stagedMaintenance?.Reserve();
            var maintenance = stagedMaintenance ?? builtMaintenance!;

            // Step 3: Stop only after the complete stage passes validation
            Log.Information(">> 2/{Total}  Stopping service '{ServiceName}' ...", 9, serviceName);
            WindowsServiceHelper.StopService(serviceName, serviceProcessName);

            // Step 4: Backup live config and data
            Log.Information(">> 3/{Total}  Backing up config and data files ...", 9);
            var backup = WindowsServiceHelper.BackupPreservedState(installPath, backupDir, archivePath);



            // Remove stale files and copy
            Log.Information("  Cleaning stale files before copy ...");
            WindowsServiceHelper.RemoveStaleInstallContent(installPath, stageDir);
            WindowsServiceHelper.CopyDirectory(stageDir, installPath);
            CopyBrainSlotRuntimeConfig(RootDirectory, installPath);

            // Verify launcher sidecar
            var launcherPath = Path.Combine(installPath, LauncherExeName);
            if (File.Exists(launcherPath))
                Log.Information("  Launcher sidecar present: {Path}", launcherPath);

            Log.Information("  Publish complete.");

            // Clean up staging dir (only if we created it)
            if (!SkipBuild && Directory.Exists(stageDir))
                Directory.Delete(stageDir, true);

            // Step 5: Restore config and data
            Log.Information(">> 4/{Total}  Restoring config and data files ...", 8);
            WindowsServiceHelper.RestorePreservedState(backupDir, installPath);

            // Step 6: Ensure service registration
            Log.Information(">> 5/{Total}  Ensuring service registration ...", 9);
            WindowsServiceHelper.EnsureServiceRegistration(serviceName, installPath, mainExeName, Port);

            // Step 7: Write deployment manifest
            WindowsServiceHelper.WriteDeploymentManifest(installPath, serviceName, mainExeName, Port, "update");

            // Step 8: Start service and verify health
            Log.Information(">> 6/{Total}  Starting service '{ServiceName}' ...", 9, serviceName);
            WindowsServiceHelper.StartService(serviceName);

            Log.Information(">> 7/{Total}  Verifying health on port {Port} ...", 9, Port);
            var health = WindowsServiceHelper.CheckHealth(Port);
            if (!health.Healthy)
                throw new InvalidOperationException($"Health check failed: {health.Error}");

            // Step 9: Workspace health
            maintenance.Complete();

            Log.Information(">> 8/{Total}  Verifying workspace health checks from deployed config ...", 9);
            var wsHealth = WindowsServiceHelper.CheckWorkspaceHealth(installPath, Port);

            // Step 10: Cleanup
            Log.Information(">> 9/{Total}  Cleanup ...", 9);
            if (Directory.Exists(backupDir))
            {
                Directory.Delete(backupDir, true);
                Log.Information("  Backup directory removed.");
            }

            // Summary
            Log.Information("");
            Log.Information("=== Update complete ===");
            Log.Information("  Service : {Name} (Running)", serviceName);
            Log.Information("  Path    : {Path}", installPath);
            Log.Information("  Health  : OK");
            Log.Information("  WSHealth: OK ({Healthy}/{Checked})", wsHealth.Healthy, wsHealth.Checked);
            Log.Information("  Config  : {Restored} restored, {BackedUp} backed up",
                backup.BackedUpConfig.Length, backup.BackedUpConfig.Length);
            Log.Information("  Data    : {Restored} restored item(s), {BackedUp} backed up item(s)",
                backup.BackedUpData.Length, backup.BackedUpData.Length);
            if (backup.ArchivePath != null)
                Log.Information("  Archive : {Path}", backup.ArchivePath);
        });

    /// <summary>Validates the prebuilt Windows stage path without modifying it.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch.</remarks>
    private string RequireWindowsPublishSource()
    {
        if (string.IsNullOrWhiteSpace(PublishSource))
            throw new InvalidOperationException("--publish-source is required when --skip-build is set.");
        if (!Directory.Exists(PublishSource))
            throw new DirectoryNotFoundException($"Publish source not found: {PublishSource}");
        return PublishSource;
    }

    /// <summary>Requires elevated Linux service mutation after read-only federation checks.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch.</remarks>
    private static void RequireLinuxUpdateElevation()
    {
        var identity = LinuxServiceHelper.RunCommand("id", ["-u"]);
        if (identity.ExitCode != 0 || identity.StandardOutput.Trim() != "0")
            throw new InvalidOperationException("Linux UpdateService requires root elevation.");
    }

    /// <summary>TR-MCP-SERVICEUPDATE-001: publishes before stopping an existing Linux unit and retains recovery state.</summary>
    /// <remarks>
    /// <list type="table">
    /// <item><term>2026-11-04</term><description>TR-MCP-SERVICEUPDATE-001 criteria startup-health-wait and lifecycle (slice Z3):
    /// the health check waits through LinuxServiceHelper.WaitForStartupHealth (up to 10 minutes while the unit stays active)
    /// before the final CheckHealth, because the redeploy of 2026-11-04 stopped a server that was still starting after the
    /// 18 s that CheckHealth's defaults allow.</description></item>
    /// </list>
    /// </remarks>
    private void UpdateLinuxService(ServiceUpdatePlatform platform)
    {
        var stagedDirectory = SkipBuild
            ? string.IsNullOrWhiteSpace(PublishSource)
                ? throw new InvalidOperationException("--publish-source is required with --skip-build.")
                : Path.GetFullPath(PublishSource)
            : null;
        using var stagedMaintenance = stagedDirectory is null ? null : FederationDeploymentMaintenance.Begin(
            InstallPath, Path.Combine(stagedDirectory, platform.ExecutableName), Port, FederationMaintenanceRequestFile,
            reserve: false);
        RequireLinuxUpdateElevation();
        string stage;
        if (stagedDirectory is not null)
        {
            stage = stagedDirectory;
        }
        else
        {
            if (!SkipVersionBump)
            {
                var versionPath = RootDirectory / "GitVersion.yml";
                var source = File.ReadAllText(versionPath);
                var bump = GitVersionBumper.BumpPatch(source)
                    ?? throw new InvalidOperationException("Could not read next-version from GitVersion.yml.");
                var document = new YamlDotNet.Serialization.DeserializerBuilder().Build().Deserialize<Dictionary<object, object>>(source);
                document["next-version"] = bump.NewVersion;
                File.WriteAllText(versionPath, new YamlDotNet.Serialization.SerializerBuilder().Build().Serialize(document));
                ProcessTasks.StartProcess("git", $"-C \"{RootDirectory}\" add GitVersion.yml").AssertZeroExitCode();
            }
            stage = Path.Combine(Path.GetTempPath(), "QBrainAi-linux-publish-" + Guid.NewGuid().ToString("N"));
            var version = ResolveNuGetPackageVersion(PackageVersion, RootDirectory / "GitVersion.yml");
            DotNetPublish(settings => settings
                .SetProject(SourceDirectory / "QBrainAi.Support.Mcp" / "QBrainAi.Support.Mcp.csproj")
                .SetConfiguration("Release")
                .EnableSelfContained()
                .SetRuntime(platform.RuntimeIdentifier)
                .SetProperty("PublishSingleFile", "true")
                .SetProperty("PublishReadyToRun", "true")
                .SetProperty("IncludeNativeLibrariesForSelfExtract", "true")
                .SetProperty("PackageVersion", version)
                .SetProperty("Version", version)
                .SetProperty("InformationalVersion", version)
                .SetOutput(stage));
        }

        using var builtMaintenance = stagedMaintenance is not null ? null : FederationDeploymentMaintenance.Begin(
            InstallPath, Path.Combine(stage, platform.ExecutableName), Port, FederationMaintenanceRequestFile);
        stagedMaintenance?.Reserve();
        var maintenance = stagedMaintenance ?? builtMaintenance!;
        var helper = new LinuxServiceHelper(LinuxServiceHelper.RunCommand);
        var receipt = helper.Update(new(ServiceName, Path.GetFullPath(InstallPath), stage,
                Path.GetFullPath(LinuxBackupRoot), platform.RuntimeIdentifier, "/run/lock/mcpserver-update"),
            () => CopyBrainSlotRuntimeConfig(RootDirectory, InstallPath),
            () =>
            {
                // 2026-11-04, TR-MCP-SERVICEUPDATE-001 startup-health-wait (slice Z3): wait while the unit stays active
                // for the server to listen (it registers every workspace first) before the final health check.
                helper.WaitForStartupHealth(ServiceName, () => LinuxServiceHelper.ProbeHealth(Port));
                var health = WindowsServiceHelper.CheckHealth(Port);
                if (!health.Healthy) throw new InvalidOperationException("Updated service HTTP health check failed.");
                WindowsServiceHelper.RequireHealthyWorkspaces(WindowsServiceHelper.CheckWorkspaceHealth(InstallPath, Port));
                WindowsServiceHelper.WriteDeploymentManifest(InstallPath, ServiceName, platform.ExecutableName, Port, "update");
            });
        maintenance.Complete();
        Log.Information("Linux update verified. Service: {Service}; PID: {Pid}; archive: {Archive}; SHA256: {Hash}",
            ServiceName, receipt.MainPid, receipt.ArchivePath, receipt.ArchiveSha256);
        if (!SkipBuild) Directory.Delete(stage, true);
    }
}
