using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Diagnostics;
using System.Security.Cryptography;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Clones an authorized project's public branch into its configured host-local destination.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-CloneRefusesNonemptyTarget and ac-UnauthorizedProjectDenied,
/// FR-MCP-185 ac-ForeignProjectCloneDenied, TR-MCP-FEDERATION-003/012, TEST-MCP-224/233.
/// The caller must first authorize the exact local route and select a registered remote.
/// The pinned Dolt client enforces the origin and TLS policy before acquiring or transmitting credentials.</remarks>
internal sealed class FederationInitialCloneService(FederationBranchEditLeaseStore gates)
{
    // The exact pinned Dolt launcher passes this one nonsecret pipe reference to the helper.
    private const string CredentialPipeVariable = "QBRAIN_PHASE0_TOKEN_PIPE";
    private const string TransportPolicyVariable = "DOLT_FEDERATION_TRANSPORT_POLICY";

    /// <summary>Refuses a nonempty or redirected target before starting the native clone.</summary>
    /// <param name="route">The already authorized, configured local enrollment and branch.</param>
    /// <param name="remote">The registered public remote and host-local native transport configuration.</param>
    /// <param name="readReference">Reads the invocation-local project grant after target preflight.</param>
    /// <param name="cancellationToken">Cancels startup or terminates the owned native process.</param>
    /// <exception cref="FederationHistoryException">The target or native transport cannot be used safely.</exception>
    internal async Task CloneAsync(FederationProjectRoute route, FederationNativeCloneRemote remote,
        Func<CancellationToken, ValueTask<string?>> readReference,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(remote);
        await CloneConfiguredAsync(route, () => remote, readReference, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Preflights the exact enrolled target under the clone gate before resolving remote configuration.</summary>
    /// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics and ac-CloneRefusesNonemptyTarget;
    /// TR-MCP-FEDERATION-003 and TEST-MCP-224.</remarks>
    /// <param name="route">Authorized local project and branch.</param>
    /// <param name="resolveRemote">Resolves the registered remote after the destination check.</param>
    /// <param name="readReference">Reads the narrowly scoped grant only when native clone is ready.</param>
    /// <param name="cancellationToken">Cancels the clone.</param>
    internal async Task CloneConfiguredAsync(FederationProjectRoute route, Func<FederationNativeCloneRemote> resolveRemote,
        Func<CancellationToken, ValueTask<string?>> readReference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (!FederationBranchLifecycleService.IsOrdinaryBranch(route.Branch) || !Path.IsPathFullyQualified(route.LocalPath))
            throw new FederationHistoryException("invalid_request");

        var destination = Path.GetFullPath(route.LocalPath);
        // All requests for this enrolled path share a clone gate across its branch selections.
        await using var gate = await gates.EnterAsync(route.Scope with { Branch = "clone/" }, cancellationToken)
            .ConfigureAwait(false);
        VerifyEmptyDestination(destination);
        await CloneToDirectoryAsync(route.Branch, destination, resolveRemote(), readReference, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Clones the subscribed branch into an operation-owned directory using the existing pinned read transport.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
    /// FR-MCP-180 ac-CleanMergeCanFailDomainValidation, TR-MCP-FEDERATION-005/007 and TEST-MCP-226/228.
    /// The caller owns the private parent and must dispose the clone after use.</remarks>
    internal static async Task<DirectoryInfo> CloneIncomingAsync(string branch, DirectoryInfo privateParent,
        FederationNativeCloneRemote remote, Func<CancellationToken, ValueTask<string?>> readReference,
        CancellationToken cancellationToken)
    {
        if (!FederationBranchLifecycleService.IsOrdinaryBranch(branch))
            throw new FederationHistoryException("invalid_request");

        var destination = privateParent.CreateSubdirectory("incoming_" + Guid.NewGuid().ToString("N"));
        await CloneToDirectoryAsync(branch, destination.FullName, remote, readReference, cancellationToken).ConfigureAwait(false);
        return destination;
    }

    /// <summary>Checks the chosen destination before invoking the same native read transport for either clone operation.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, TR-MCP-FEDERATION-005 and TEST-MCP-226. Shares the Ph5 clone checks.</remarks>
    private static async Task CloneToDirectoryAsync(string branch, string destination, FederationNativeCloneRemote remote,
        Func<CancellationToken, ValueTask<string?>> readReference, CancellationToken cancellationToken)
    {
        VerifyEmptyDestination(destination);
        await VerifyRemoteAsync(remote, cancellationToken).ConfigureAwait(false);
        VerifyEmptyDestination(destination);
        await InvokeNativeAsync(remote, null, ["clone", "--branch", branch, remote.Endpoint.AbsoluteUri, destination],
            readReference, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Uploads only the explicitly named committed ref of an isolated local snapshot to its exact private HTTPS route.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178, FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy,
    /// TR-MCP-FEDERATION-005/012 and TEST-MCP-226/233. The snapshot is owned by the caller for this invocation.</remarks>
    internal static async Task PushCandidateAsync(string snapshot, string branch, FederationNativeCloneRemote remote,
        Func<CancellationToken, ValueTask<string?>> readReference, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(snapshot) || !Directory.Exists(Path.Combine(snapshot, ".dolt")) ||
            !FederationBranchLifecycleService.IsOrdinaryBranch(branch))
            throw new FederationHistoryException("invalid_request");

        await VerifyRemoteAsync(remote, cancellationToken).ConfigureAwait(false);
        var alias = "federation-" + Guid.NewGuid().ToString("N");
        await InvokeNativeAsync(remote, snapshot, ["push", alias, branch + ":main"], readReference, cancellationToken,
            [(snapshot, ["remote", "add", alias, remote.Endpoint.AbsoluteUri])]).ConfigureAwait(false);
    }

    /// <summary>Publishes exactly the requested commit from a new private clone of the node's detached archive.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178, TR-MCP-FEDERATION-005 and TEST-MCP-226.
    /// The reset is limited to this new working copy. The node's live branch and drafts are never open in the native client.</remarks>
    internal static async Task PushArchivedCandidateAsync(string archive, string branch, string head, FederationNativeCloneRemote remote,
        Func<CancellationToken, ValueTask<string?>> readReference, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(archive) || !FederationBranchLifecycleService.IsOrdinaryBranch(branch) ||
            !FederationHistorySql.IsHash(head))
            throw new FederationHistoryException("invalid_request");

        await VerifyRemoteAsync(remote, cancellationToken).ConfigureAwait(false);
        await PushArchivedRefAsync(archive, branch, "main", head, remote, readReference, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Transfers only the four archived review refs to the direct private native endpoint.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.
    /// The caller binds the repository and grant to the review. A receiver must re-read exact refs before recording a receipt.</remarks>
    internal static async Task PushArchivedReviewAsync(string archive, FederationArchivedConflict review,
        FederationNativeCloneRemote remote, Func<CancellationToken, ValueTask<string?>> readReference,
        CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(archive))
            throw new FederationHistoryException("invalid_request");

        var pins = review.ReadPins();
        await VerifyRemoteAsync(remote, cancellationToken).ConfigureAwait(false);
        var scratch = Directory.CreateTempSubdirectory("qbrain-fed-review-transfer-");
        try
        {
            var snapshot = Path.Combine(scratch.FullName, "refs");
            var alias = "federation-" + Guid.NewGuid().ToString("N");
            var prepare = new List<(string Directory, IReadOnlyList<string> Arguments)>
            {
                (scratch.FullName, ["clone", "--branch", pins[0].Branch, new Uri(archive).AbsoluteUri, snapshot]),
                (snapshot, ["remote", "add", alias, remote.Endpoint.AbsoluteUri]),
            };
            foreach (var (branch, head) in pins)
            {
                var transfer = "transfer-" + Guid.NewGuid().ToString("N");
                prepare.Add((snapshot, ["fetch", "origin", branch]));
                prepare.Add((snapshot, ["branch", transfer, head]));

                // Keep the checkout at the clean base. Push the retained commit without resetting to a disputed working root.
                await InvokeNativeAsync(remote, snapshot, ["push", alias, transfer + ":" + branch],
                    readReference, cancellationToken, prepare).ConfigureAwait(false);
                prepare.Clear();
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    /// <summary>Uses a new checkout per ref so a reset never mutates a retained archive or an owner working set.</summary>
    private static async Task PushArchivedRefAsync(string archive, string branch, string target, string head,
        FederationNativeCloneRemote remote, Func<CancellationToken, ValueTask<string?>> readReference, CancellationToken cancellationToken)
    {
        var scratch = Directory.CreateTempSubdirectory("qbrain-fed-candidate-");
        try
        {
            var snapshot = Path.Combine(scratch.FullName, "candidate");
            var alias = "federation-" + Guid.NewGuid().ToString("N");
            await InvokeNativeAsync(remote, snapshot, ["push", alias, branch + ":" + target], readReference, cancellationToken,
                [
                    (scratch.FullName, ["clone", "--branch", branch, new Uri(archive).AbsoluteUri, snapshot]),
                    (snapshot, ["reset", "--hard", head]),
                    (snapshot, ["remote", "add", alias, remote.Endpoint.AbsoluteUri]),
                ]).ConfigureAwait(false);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    /// <summary>Passes a node reference credential to the pinned native invocation over its private current-user broker.</summary>
    /// <remarks>2026-12-11: FR-MCP-185 ac-UnknownCertificatePinRejected, TR-MCP-FEDERATION-012, TEST-MCP-233.</remarks>
    private static async Task InvokeNativeAsync(FederationNativeCloneRemote remote, string? workingDirectory,
        IReadOnlyList<string> arguments, Func<CancellationToken, ValueTask<string?>> readReference, CancellationToken cancellationToken,
        IReadOnlyList<(string Directory, IReadOnlyList<string> Arguments)>? prepare = null)
    {
        var referenceToken = await readReference(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(referenceToken) || referenceToken.Length > 4096 ||
            referenceToken.Any(value => char.IsWhiteSpace(value) || char.IsControl(value)))
            throw new FederationHistoryException("invalid_token");

        using var brokerStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var helperOrigin = remote.Endpoint.GetLeftPart(UriPartial.Authority);
        var state = Directory.CreateTempSubdirectory("qbrain-fed-clone-");
        try
        {
            var pipeName = OperatingSystem.IsWindows()
                ? "qbrain-federation-" + Guid.NewGuid().ToString("N")
                : Path.Combine(state.FullName, "broker");
            using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(pipeName, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            var serving = ServeCredentialAsync(pipe, helperOrigin, referenceToken, brokerStop.Token);
            try
            {
                var directory = workingDirectory ?? state.FullName;
                if (prepare is not null)
                {
                    foreach (var step in prepare)
                        await RunNativeAsync(step.Directory, step.Arguments, remote, state.FullName, pipeName, cancellationToken)
                            .ConfigureAwait(false);
                }
                await RunNativeAsync(directory, arguments, remote, state.FullName, pipeName, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                await brokerStop.CancelAsync().ConfigureAwait(false);
                await serving.ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new FederationHistoryException("remote_unavailable");
        }
        finally
        {
            state.Delete(recursive: true);
        }
    }

    /// <summary>Rejects files, existing contents and filesystem links along the configured destination.</summary>
    private static void VerifyEmptyDestination(string destination)
    {
        var target = new DirectoryInfo(destination);
        if (target.Parent is null)
            throw new FederationHistoryException("target_not_empty");

        for (DirectoryInfo? current = target; current is not null; current = current.Parent)
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current.FullName);
            }
            catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                continue;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                throw new FederationHistoryException("target_not_empty");
        }

        if (target.Exists && target.EnumerateFileSystemInfos().Any())
            throw new FederationHistoryException("target_not_empty");
    }

    /// <summary>Requires the registered HTTPS remote and exact native executable before opening any connection.</summary>
    internal static async Task VerifyRemoteAsync(FederationNativeCloneRemote remote, CancellationToken cancellationToken)
    {
        if (!remote.Endpoint.IsAbsoluteUri || remote.Endpoint.Scheme != Uri.UriSchemeHttps ||
            remote.Endpoint.UserInfo.Length != 0 || remote.Endpoint.Query.Length != 0 ||
            remote.Endpoint.Fragment.Length != 0 || remote.Endpoint.AbsolutePath == "/" ||
            !Path.IsPathFullyQualified(remote.ExecutablePath) || !Path.IsPathFullyQualified(remote.TransportPolicyPath) ||
            !File.Exists(remote.ExecutablePath) || !File.Exists(remote.TransportPolicyPath))
            throw new FederationHistoryException("remote_unavailable");

        await using var executable = File.OpenRead(remote.ExecutablePath);
        var actual = await SHA256.HashDataAsync(executable, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(Convert.ToHexString(actual), remote.ExecutableSha256, StringComparison.OrdinalIgnoreCase))
            throw new FederationHistoryException("remote_unavailable");
    }

    /// <summary>Relays a token only to this invocation's current-user helper and only for its exact HTTPS origin.</summary>
    private static async Task ServeCredentialAsync(NamedPipeServerStream pipe, string origin, string referenceToken,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    using var reader = new StreamReader(pipe, leaveOpen: true);
                    var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line is null || line.Length > 4096)
                        continue;

                    using var request = JsonDocument.Parse(line);
                    var properties = request.RootElement.ValueKind == JsonValueKind.Object
                        ? request.RootElement.EnumerateObject().ToArray() : [];
                    if (properties is not [{ Name: "uri", Value.ValueKind: JsonValueKind.String } selector] ||
                        !Uri.TryCreate(selector.Value.GetString(), UriKind.Absolute, out var selected) ||
                        selected.UserInfo.Length != 0 || selected.Query.Length != 0 || selected.Fragment.Length != 0 ||
                        selected.AbsolutePath != "/" ||
                        !string.Equals(selected.GetLeftPart(UriPartial.Authority), origin, StringComparison.Ordinal))
                        continue;

                    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true);
                    var reply = new FederationNativeHelperResponse(new() { ["Proxy-Authorization"] = ["Bearer " + referenceToken] });
                    var response = JsonSerializer.Serialize(reply, FederationEnrollmentJsonContext.Default.FederationNativeHelperResponse);
                    await writer.WriteLineAsync(response.AsMemory(), cancellationToken).ConfigureAwait(false);
                    await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or JsonException)
                {
                    // The helper will report its own stable failure when its private connection closes.
                }
                finally
                {
                    pipe.Disconnect();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Process exit owns the broker lifetime.
        }
    }

    /// <summary>Runs the pinned native transport without exposing its arguments or private diagnostics in responses.</summary>
    private static async Task RunNativeAsync(string workingDirectory, IReadOnlyList<string> arguments, FederationNativeCloneRemote remote,
        string stateDirectory, string pipeName, CancellationToken cancellationToken)
    {
        var start = CreatePrivateNativeProcess(remote.ExecutablePath, workingDirectory, stateDirectory, arguments);
        start.Environment[TransportPolicyVariable] = remote.TransportPolicyPath;
        start.Environment[CredentialPipeVariable] = pipeName;

        cancellationToken.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new FederationHistoryException("remote_unavailable");
        process.StandardInput.Close();
        var stdout = ObserveDiagnosticAsync(process.StandardOutput);
        var stderr = ObserveDiagnosticAsync(process.StandardError);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        finally
        {
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        }

        if (process.ExitCode != 0)
            throw new FederationHistoryException(await stderr.ConfigureAwait(false) ??
                await stdout.ConfigureAwait(false) ?? "remote_unavailable");
    }

    /// <summary>Creates a native process that reads configuration only from invocation-owned state.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, TEST-MCP-226/228. Local inspection does not inherit the remote credential pipe.</remarks>
    internal static ProcessStartInfo CreatePrivateNativeProcess(string executablePath, string workingDirectory,
        string stateDirectory, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(executablePath)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        start.Environment.Clear();
        start.Environment["PATH"] = Path.GetDirectoryName(executablePath)!;
        start.Environment["HOME"] = stateDirectory;
        start.Environment["USERPROFILE"] = stateDirectory;
        start.Environment["TMPDIR"] = stateDirectory;
        start.Environment["TMP"] = stateDirectory;
        start.Environment["TEMP"] = stateDirectory;
        if (OperatingSystem.IsWindows())
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            start.Environment["SystemRoot"] = windows;
            start.Environment["WINDIR"] = windows;
        }

        start.Environment["DOLT_ROOT_PATH"] = stateDirectory;
        start.Environment["DOLT_DISABLE_VERSION_CHECKS"] = "true";
        start.Environment["DOLT_DISABLE_EVENT_FLUSH"] = "true";
        return start;
    }

    /// <summary>Drains private diagnostics and recognizes only the pinned native client's public codes.</summary>
    private static async Task<string?> ObserveDiagnosticAsync(StreamReader reader)
    {
        string? code = null;
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line is "federation_transport_policy_invalid" or "credential_origin_refused" or
                "credential_helper_failed" or "credential_helper_response_invalid" or
                "credential_helper_cancelled" or "tls_peer_untrusted")
                code ??= line;
        }

        return code;
    }
}

/// <summary>Identifies an authorized public clone source and the installed strict native transport.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-CloneRefusesNonemptyTarget and FR-MCP-185 ac-ForeignProjectCloneDenied.
/// TR-MCP-FEDERATION-003/012, TEST-MCP-224/233. This configuration holds no bearer credentials.</remarks>
internal sealed record FederationNativeCloneRemote(
    Uri Endpoint, string ExecutablePath, string ExecutableSha256, string TransportPolicyPath);

/// <summary>Transfers the existing upstream helper response over the invocation-local pipe.</summary>
/// <remarks>2026-12-11: FR-MCP-185 ac-UnknownCertificatePinRejected, TR-MCP-FEDERATION-012, TEST-MCP-233.</remarks>
internal sealed record FederationNativeHelperResponse(Dictionary<string, string[]> Headers);
