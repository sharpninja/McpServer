using System.Diagnostics;
using System.Globalization;

namespace QBrainAi.ProcessTree.TestHelper;

/// <summary>
/// Creates a native descendant immediately and records its process identifier before exiting.
/// </summary>
internal static class Program
{
    /// <summary>Runs the immediate-descendant probe, argv echo or isolated federation owner.</summary>
    /// <param name="arguments">Mode selector and inputs for the chosen disposable process fixture.</param>
    /// <returns>The selected fixture process exit code.</returns>
    /// <remarks>2026-11-26: TASK-FEDPH0-006 B9, FR-MCP-189 ac-LeaseLostDuringWriteRejected and
    /// ac-CommitRetryReturnsSameHash, TR-MCP-FEDERATION-016 and TEST-MCP-237. Routes guard and reopen
    /// to the same exclusive disposable owner entry point as the crash fixtures.
    /// 2026-11-26: FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit, TR-MCP-FEDERATION-016
    /// and TEST-MCP-237. Accepts the disposable worker wait and fresh owner read modes.</remarks>
    private static int Main(string[] arguments)
    {
        if (arguments.Length > 1 && string.Equals(arguments[0], "--federation-publication", StringComparison.Ordinal))
            return FederationPublicationProcess.RunAsync(arguments[1..]).GetAwaiter().GetResult();

        if (arguments.Length == 4 && arguments[0] == "--federation-owner" &&
            arguments[3] is "edit" or "observe" or "commit-before-history" or "commit-after-history" or "commit-after-receipt" or "commit-retry" or "guard" or "guard-reopen" or "worker" or "worker-reopen")
        {
            return FederationOwnerProcess.Run(arguments[1], arguments[2], arguments[3]);
        }

        if (arguments.Length >= 1 &&
            string.Equals(arguments[0], "--argv-echo", StringComparison.Ordinal))
        {
            var payload = new string[arguments.Length - 1];
            Array.Copy(arguments, 1, payload, 0, payload.Length);
            Console.Out.Write(System.Text.Json.JsonSerializer.Serialize(payload));
            return 0;
        }

        if (arguments.Length != 1)
            return 64;

        var startInfo = new ProcessStartInfo(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "ping.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-n");
        startInfo.ArgumentList.Add("31");
        startInfo.ArgumentList.Add("127.0.0.1");

        using var descendant = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Unable to launch the native descendant.");
        File.WriteAllText(
            arguments[0],
            descendant.Id.ToString(CultureInfo.InvariantCulture));
        return 0;
    }
}
