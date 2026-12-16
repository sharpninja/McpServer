using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Owns native SQL access to a single privately cloned incoming project for merge validation.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
/// FR-MCP-180 ac-CleanMergeCanFailDomainValidation, TR-MCP-FEDERATION-005/007 and TEST-MCP-226/228.
/// The process runs with a private privilege file and no default root identity or native remote listener.</remarks>
internal sealed class FederationIncomingStage(
    Process process, Task output, Task errors, DirectoryInfo state, string connectionString,
    string branchConnectionString) : IAsyncDisposable
{
    private const string ClonePrefix = "incoming_";
    private const string StageUser = "federation_stage";

    /// <summary>Gets the operation-scoped SQL connection for this isolated clone.</summary>
    internal string ConnectionString { get; } = connectionString;

    /// <summary>Gets the SQL connection scoped to the exact incoming branch verified during stage startup.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-DirtyBranchDefersApply and ac-IncompatibleSchemaDoesNotApply,
    /// FR-MCP-186 ac-FeatureBranchSchemaCatchUp, TR-MCP-FEDERATION-008/013 and TEST-MCP-229/234.</remarks>
    internal string BranchConnectionString { get; } = branchConnectionString;

    /// <summary>Starts one isolated SQL listener after initializing its generated account without a listener.</summary>
    /// <returns>A stage whose process and private configuration are owned by the caller.</returns>
    internal static async Task<FederationIncomingStage> OpenAsync(FederationNativeCloneRemote remote,
        DirectoryInfo clone, string branch, CancellationToken cancellationToken)
    {
        if (clone.Parent is not { } storage || !clone.Name.StartsWith(ClonePrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(clone.Name.AsSpan(ClonePrefix.Length), "N", out _) ||
            !Directory.Exists(Path.Combine(clone.FullName, ".dolt")) ||
            !FederationBranchLifecycleService.IsOrdinaryBranch(branch))
            throw new FederationHistoryException("invalid_request");

        await FederationInitialCloneService.VerifyRemoteAsync(remote, cancellationToken).ConfigureAwait(false);
        var state = Directory.CreateTempSubdirectory("qbrain-fed-stage-");
        FederationIncomingStage? stage = null;
        try
        {
            var privilegeFile = Path.Combine(state.FullName, "privileges.db");
            var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var settings = new MySqlConnectionStringBuilder
            {
                Server = IPAddress.Loopback.ToString(),
                Port = ReserveLoopbackPort(),
                UserID = StageUser,
                Password = password,
                Database = clone.Name,
                Pooling = false,
                ConnectionTimeout = 1,
                SslMode = MySqlSslMode.Disabled,
            };

            using var readiness = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readiness.CancelAfter(TimeSpan.FromSeconds(15));
            await InitializeAccountAsync(remote.ExecutablePath, clone, state, privilegeFile, password, readiness.Token)
                .ConfigureAwait(false);

            List<string> arguments =
            [
                "sql-server", "--host", settings.Server, "--port", settings.Port.ToString(CultureInfo.InvariantCulture),
                "--data-dir", storage.FullName, "--privilege-file", privilegeFile, "--skip-root-user-initialization",
            ];
            if (!OperatingSystem.IsWindows())
            {
                arguments.Add("--socket");
                arguments.Add(Path.Combine(state.FullName, "sql.sock"));
            }

            var start = FederationInitialCloneService.CreatePrivateNativeProcess(remote.ExecutablePath, state.FullName,
                state.FullName, arguments);
            var process = Process.Start(start) ?? throw new FederationHistoryException("remote_unavailable");
            var catalogConnectionString = settings.ConnectionString;
            settings.Database = $"{clone.Name}/{branch}";
            stage = new(process, process.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null), state, catalogConnectionString,
                settings.ConnectionString);
            process.StandardInput.Close();
            await stage.WaitForBranchAsync(branch, readiness.Token).ConfigureAwait(false);
            return stage;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (stage is not null)
                await stage.DisposeAsync().ConfigureAwait(false);
            else
                state.Delete(recursive: true);
            throw new FederationHistoryException("remote_unavailable");
        }
        catch
        {
            if (stage is not null)
                await stage.DisposeAsync().ConfigureAwait(false);
            else
                state.Delete(recursive: true);
            throw;
        }
    }

    /// <summary>Stops the owned process before removing its private configuration directory.</summary>
    public async ValueTask DisposeAsync()
    {
        using (process)
        {
            await StopAsync(process).ConfigureAwait(false);
            await Task.WhenAll(output, errors).ConfigureAwait(false);
        }

        state.Delete(recursive: true);
    }

    /// <summary>Allows only the generated account to connect to the operation-owned catalog.</summary>
    private static async Task InitializeAccountAsync(string executable, DirectoryInfo clone, DirectoryInfo state,
        string privilegeFile, string password, CancellationToken cancellationToken)
    {
        var start = FederationInitialCloneService.CreatePrivateNativeProcess(executable, clone.FullName, state.FullName,
            ["--privilege-file", privilegeFile, "sql"]);
        using var process = Process.Start(start) ?? throw new FederationHistoryException("remote_unavailable");
        var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        // The catalog name is a validated generated identifier. The hexadecimal password is sent over stdin.
        try
        {
            await process.StandardInput.WriteLineAsync($"""
                CREATE USER '{StageUser}'@'127.0.0.1' IDENTIFIED BY '{password}';
                GRANT ALL PRIVILEGES ON `{clone.Name}`.* TO '{StageUser}'@'127.0.0.1';
                GRANT EXECUTE ON PROCEDURE `{clone.Name}`.dolt_remote TO '{StageUser}'@'127.0.0.1';
                GRANT EXECUTE ON PROCEDURE `{clone.Name}`.dolt_fetch TO '{StageUser}'@'127.0.0.1';
                GRANT EXECUTE ON PROCEDURE `{clone.Name}`.dolt_push TO '{StageUser}'@'127.0.0.1';
                DROP USER IF EXISTS 'root'@'localhost', 'root'@'%';
                """.AsMemory(), cancellationToken).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0 || !File.Exists(privilegeFile))
                throw new FederationHistoryException("remote_unavailable");
        }
        finally
        {
            await StopAsync(process).ConfigureAwait(false);
            await Task.WhenAll(output, errors).ConfigureAwait(false);
        }
    }

    /// <summary>Waits for the unique catalog and branch to authenticate before using the stage.</summary>
    private async Task WaitForBranchAsync(string branch, CancellationToken cancellationToken)
    {
        while (!process.HasExited)
        {
            try
            {
                await using var connection = new MySqlConnection(BranchConnectionString);
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                var active = await FederationDetachedRefTransfer.ScalarAsync(connection, "SELECT ACTIVE_BRANCH()",
                    cancellationToken).ConfigureAwait(false);
                if (string.Equals(active as string, branch, StringComparison.Ordinal))
                    return;
                throw new FederationHistoryException("head_changed");
            }
            catch (MySqlException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
            }
        }

        throw new FederationHistoryException("remote_unavailable");
    }

    /// <summary>Selects a loopback port and releases it for the owned native process.</summary>
    private static uint ReserveLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return (uint)((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Stops and joins the exact owned native process, including on cancellation.</summary>
    private static async Task StopAsync(Process child)
    {
        if (!child.HasExited)
            child.Kill(entireProcessTree: true);
        await child.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
    }
}