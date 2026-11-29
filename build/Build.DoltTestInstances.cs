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
    /// 2026-11-24, F03/F05 remediation: stage and validate the result before confirming its run.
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

    /// <summary>Publishes one validated result and abandons only the private invocation on a start failure.</summary>
    /// <remarks>
    /// 2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
    /// Announce the invocation before launch so a caller can recover an exact published receipt
    /// if its process exits while handing off the selector.
    /// </remarks>
    private void RunDoltTestInstance(string operation)
    {
        var script = RootDirectory / "tools" / "powershell" / "federation" / "Invoke-DoltTestInstance.ps1";
        var invocation = operation == "Start" ? Guid.NewGuid().ToString("N") : null;
        if (invocation is not null)
        {
            Console.Error.WriteLine($"DOLT_TEST_INVOCATION={invocation}");
            Console.Error.Flush();
        }

        var resultPath = Path.GetTempFileName();

        RunDoltResultHandoff(operation, resultPath, invocation,
            (runnerOperation, runnerPath, runnerInvocation, timeout) =>
                InvokeDoltTestRunner(script, runnerOperation, runnerPath, runnerInvocation, timeout),
            ReadDoltTestResult, File.Delete, static result =>
            {
                Console.WriteLine(JsonSerializer.Serialize(result));
                Console.Out.Flush();
            });
    }

    /// <summary>Orders private Dolt result cleanup and public selector publication.</summary>
    /// <param name="operation">The public Start or Stop operation.</param>
    /// <param name="resultPath">The private temporary result file for this call.</param>
    /// <param name="invocation">The exact startup invocation, or null for Stop.</param>
    /// <param name="run">Invokes an operation against the existing Dolt runner.</param>
    /// <param name="readResult">Reads and validates the private selectors.</param>
    /// <param name="deleteResult">Deletes the private result file.</param>
    /// <param name="publish">Writes the validated selectors to the caller.</param>
    /// <exception cref="AggregateException">Start failed and one or more cleanup operations also failed.</exception>
    /// <remarks>
    /// 2026-11-24, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234,
    /// ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.
    /// Delete the private Start result before publishing. Preserve the primary failure and any
    /// ordered compensation failures. Stop keeps its direct result handoff and final file cleanup.
    /// </remarks>
    internal static void RunDoltResultHandoff(string operation, string resultPath, string? invocation,
        Action<string, string?, string?, int> run, Func<string, JsonElement> readResult, Action<string> deleteResult,
        Action<JsonElement> publish)
    {
        if (operation == "Stop")
        {
            try
            {
                run(operation, resultPath, invocation, 180_000);
                publish(readResult(resultPath));
            }
            finally
            {
                deleteResult(resultPath);
            }
            return;
        }

        var deletionAttempted = false;
        try
        {
            run(operation, resultPath, invocation, 180_000);
            var result = readResult(resultPath);
            run("Confirm", resultPath, invocation, 30_000);

            deletionAttempted = true;
            deleteResult(resultPath);
            publish(result);
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            try
            {
                run("Abandon", null, invocation, 30_000);
            }
            catch (Exception abandonFailure)
            {
                errors.Add(abandonFailure);
            }

            if (!deletionAttempted)
            {
                try
                {
                    deleteResult(resultPath);
                }
                catch (Exception deletionFailure)
                {
                    errors.Add(deletionFailure);
                }
            }

            if (errors.Count > 1)
                throw new AggregateException($"Dolt startup and cleanup failed for invocation {invocation}. Check its retained run receipts.", errors);
            throw;
        }
    }

    /// <summary>Reads the private result as exactly two numeric selectors before confirming or displaying it.</summary>
    private static JsonElement ReadDoltTestResult(string resultPath)
    {
        using var result = JsonDocument.Parse(File.ReadAllText(resultPath));
        var value = result.RootElement;
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 2 ||
            !value.TryGetProperty("port", out var port) || port.ValueKind != JsonValueKind.Number ||
            !port.TryGetInt32(out var portNumber) || portNumber is < 1024 or > 65535 ||
            !value.TryGetProperty("processId", out var identifier) || identifier.ValueKind != JsonValueKind.Number ||
            !identifier.TryGetInt32(out var processId) || processId < 1)
            throw new InvalidOperationException("Dolt test runner returned invalid process selectors.");

        return value.Clone();
    }

    /// <summary>Invokes and bounds one runner call while its separately supervised fixture can outlive Nuke.</summary>
    /// <remarks>2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
    /// Reports durable confirmation on the diagnostic stream before handing off the selector.</remarks>
    private void InvokeDoltTestRunner(AbsolutePath script, string operation, string? resultPath, string? invocation, int timeout)
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh")
        {
            UseShellExecute = false,
        };

        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script.ToString(),
                     "-Operation", operation, "-RepositoryRoot", RootDirectory.ToString() })
            start.ArgumentList.Add(argument);

        if (resultPath is not null)
        {
            start.ArgumentList.Add("-ResultPath");
            start.ArgumentList.Add(resultPath);
        }

        if (invocation is not null)
        {
            start.ArgumentList.Add("-InvocationId");
            start.ArgumentList.Add(invocation);
            start.ArgumentList.Add("-CallerProcessId");
            start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        }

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
        if (!shell.WaitForExit(timeout))
        {
            // The durable run owns its fixture. Terminate only the short-lived runner here.
            try
            {
                shell.Kill();
            }
            catch (InvalidOperationException) when (shell.HasExited)
            {
            }
            if (!shell.WaitForExit(5_000))
                throw new TimeoutException($"Dolt test runner {operation} did not exit after its deadline and termination request.");
            throw new TimeoutException($"Dolt test runner {operation} exceeded its deadline.");
        }
        if (shell.ExitCode != 0)
            throw new InvalidOperationException($"Dolt test runner failed with exit code {shell.ExitCode}.");
        if (operation == "Confirm")
        {
            Console.Error.WriteLine($"DOLT_TEST_CONFIRMED={invocation}");
            Console.Error.Flush();
        }
    }
}
