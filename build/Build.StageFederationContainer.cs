using System.Text.RegularExpressions;
using Nuke.Common;
using Nuke.Common.Tooling;
using Serilog;

partial class Build
{
    [Parameter("Local image tag for the combined Linux QBrain and Dolt package")]
    readonly string FederationContainerTag = "qbrain-ai:local";

    /// <summary>Builds the combined Linux package without changing service or routing state.</summary>
    /// <remarks>2026-12-23, TASK-FEDCUT-001 and TEST-MCP-234. The exact image is staged for disposable verification and separate release authorization.</remarks>
    public Target StageFederationContainer => _ => _
        .Description("Build a local QBrain and Dolt Linux container image")
        .Requires(() => OperatingSystem.IsLinux())
        .Executes(() =>
        {
            if (!Regex.IsMatch(FederationContainerTag, @"\A[a-z0-9][a-z0-9._/-]*:[A-Za-z0-9_][A-Za-z0-9_.-]*\z"))
                throw new InvalidOperationException("Specify an explicit local image tag.");

            ProcessTasks.StartProcess(
                "docker",
                $"build --pull --tag {FederationContainerTag} --file Dockerfile .",
                workingDirectory: RootDirectory)
                .AssertZeroExitCode();

            var image = ProcessTasks.StartProcess(
                "docker",
                $"image inspect --format {{{{.Id}}}} {FederationContainerTag}",
                workingDirectory: RootDirectory,
                logOutput: false)
                .AssertZeroExitCode();
            Log.Information("Combined QBrain and Dolt image {ImageTag} staged as {ImageId}",
                FederationContainerTag, image.Output.Single().Text);
        });
}
