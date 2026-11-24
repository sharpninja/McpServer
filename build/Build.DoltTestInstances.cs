using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Nuke.Common;
using Nuke.Common.IO;

partial class Build
{
    [Parameter("Loopback port returned by StartDoltTestInstance", Name = "dolt-test-port")]
    readonly int? DoltTestPort = null;

    [Parameter("Process ID returned by StartDoltTestInstance", Name = "dolt-test-process-id")]
    readonly int? DoltTestProcessId = null;

    /// <summary>Starts a disposable Dolt SQL process and writes its port and process ID as a JSON line.</summary>
    /// <remarks>
    /// 2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234; ac-StartIsolatedDoltTestInstance and
    /// ac-DoltTestInstanceStartupCleansUp. The native runner verifies SQL readiness before
    /// publishing selectors and cleans up failures without using elevation or SCM.
    /// </remarks>
    public Target StartDoltTestInstance => _ => _
        .Description("Start one isolated loopback Dolt test process and print its port and processId as JSON")
        .Executes(() =>
        {
            if (DoltTestPort is not null || DoltTestProcessId is not null)
                throw new ArgumentException("StartDoltTestInstance chooses its own port and process ID.");

            RunDoltTestInstance("Start");
        });

    /// <summary>Stops the exact disposable Dolt process selected by its recorded port or process ID.</summary>
    /// <remarks>
    /// 2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234; ac-StopOwnedDoltTestInstance.
    /// Exactly one selector is required. The worktree-local runner validates the live process and
    /// its listener before terminating it and retains the run's evidence.
    /// </remarks>
    public Target StopDoltTestInstance => _ => _
        .Description("Stop an owned Dolt test process by either --dolt-test-port or --dolt-test-process-id")
        .Executes(() =>
        {
            if ((DoltTestPort is null) == (DoltTestProcessId is null))
                throw new ArgumentException("Specify either --dolt-test-port or --dolt-test-process-id.");

            RunDoltTestInstance("Stop");
        });

    /// <summary>Runs the repository's PowerShell process fixture and forwards exactly its verified JSON result.</summary>
    private void RunDoltTestInstance(string operation)
    {
        var script = RootDirectory / "tools" / "powershell" / "federation" / "Invoke-DoltTestInstance.ps1";
        var resultPath = Path.GetTempFileName();
        try
        {
            RunDoltTestInstance(script, operation, resultPath);
        }
        finally
        {
            File.Delete(resultPath);
        }
    }

    /// <summary>Waits for the runner process itself and reads JSON from the invocation-owned result file.</summary>
    private void RunDoltTestInstance(AbsolutePath script, string operation, string resultPath)
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh")
        {
            UseShellExecute = false,
        };

        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script.ToString(),
                     "-Operation", operation, "-RepositoryRoot", RootDirectory.ToString(), "-ResultPath", resultPath })
            start.ArgumentList.Add(argument);

        if (DoltTestPort is { } port)
        {
            start.ArgumentList.Add("-Port");
            start.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        }

        if (DoltTestProcessId is { } processId)
        {
            start.ArgumentList.Add("-ProcessId");
            start.ArgumentList.Add(processId.ToString(CultureInfo.InvariantCulture));
        }

        using var shell = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Dolt test runner.");
        // A detached Dolt child may inherit job streams. The handoff is a file, so stream EOF is never a gate.
        shell.WaitForExit();
        if (shell.ExitCode != 0)
            throw new InvalidOperationException($"Dolt test runner failed with exit code {shell.ExitCode}.");

        using var result = JsonDocument.Parse(File.ReadAllText(resultPath));
        var value = result.RootElement;
        if (value.GetProperty("port").GetInt32() is < 1024 or > 65535 || value.GetProperty("processId").GetInt32() < 1)
            throw new InvalidOperationException("Dolt test runner returned invalid process selectors.");
        Console.WriteLine(JsonSerializer.Serialize(value));
    }
}
