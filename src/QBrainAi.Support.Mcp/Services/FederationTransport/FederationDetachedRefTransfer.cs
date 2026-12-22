using System.Globalization;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Transfers a committed Dolt ref through a detached store, leaving the destination working branch in place.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
/// FR-MCP-180 ac-CleanMergeCanFailDomainValidation, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit,
/// TEST-MCP-226/228/237. Shares the detached transfer used by TASK-FEDPH5-003 for TEST-MCP-229.</remarks>
internal sealed class FederationDetachedRefTransfer(MySqlConnection destination, DirectoryInfo snapshot, bool ownsSnapshot = true) : IAsyncDisposable
{
    private readonly string _alias = "fed-publish-" + Guid.NewGuid().ToString("N");
    private readonly string _remoteUrl = new Uri(snapshot.FullName).AbsoluteUri;
    private bool _destinationAttached;

    /// <summary>Writes one ref without force from the isolated candidate catalog to the detached directory.</summary>
    internal async Task PushAsync(MySqlConnection candidate, string branch, CancellationToken cancellationToken)
    {
        await AttachAsync(candidate, cancellationToken).ConfigureAwait(false);
        try
        {
            await RunAsync(candidate, "CALL DOLT_PUSH(@remote, @branch)", cancellationToken,
                ("@branch", branch)).ConfigureAwait(false);
        }
        finally
        {
            await RemoveAsync(candidate).ConfigureAwait(false);
        }
    }

    /// <summary>Imports a ref into native tracking state and verifies the exact committed object identity.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TEST-MCP-228. Reuses the operation's attached remote across the sequential input and candidate pin reads.</remarks>
    internal async Task FetchAsync(string branch, string candidateHead, CancellationToken cancellationToken)
    {
        var imported = await FetchHeadAsync(branch, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(candidateHead, imported, StringComparison.Ordinal))
            throw new FederationHistoryException("head_changed");
    }

    /// <summary>Reads the detached ref through a temporary tracking ref and leaves the destination working branch in place.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    internal async Task<string> FetchHeadAsync(string branch, CancellationToken cancellationToken)
    {
        if (!_destinationAttached)
        {
            await AttachAsync(destination, cancellationToken).ConfigureAwait(false);
            _destinationAttached = true;
        }

        await RunAsync(destination, "CALL DOLT_FETCH(@remote, @branch)", cancellationToken,
            ("@branch", branch)).ConfigureAwait(false);
        return await ScalarAsync(destination, "SELECT DOLT_HASHOF(@ref)", cancellationToken,
            ("@ref", _alias + "/" + branch)).ConfigureAwait(false) is string head
            ? head : throw new FederationHistoryException("remote_unavailable");
    }

    /// <summary>Retires the temporary tracking ref and removes only the directory created for this operation.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_destinationAttached)
                await RemoveAsync(destination).ConfigureAwait(false);
        }
        finally
        {
            if (ownsSnapshot)
                snapshot.Delete(recursive: true);
        }
    }

    /// <summary>Registers the private native remote with the provided SQL session.</summary>
    private Task AttachAsync(MySqlConnection connection, CancellationToken cancellationToken) =>
        RunAsync(connection, "CALL DOLT_REMOTE('add', @remote, @url)", cancellationToken, ("@url", _remoteUrl));

    /// <summary>Removes only the remote created for the current import.</summary>
    private Task RemoveAsync(MySqlConnection connection) =>
        RunAsync(connection, "CALL DOLT_REMOTE('remove', @remote)", CancellationToken.None);

    /// <summary>Runs a private Dolt procedure and checks its native status column.</summary>
    private async Task RunAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken,
        params (string Name, string Value)[] arguments)
    {
        var result = await ScalarAsync(connection, sql, cancellationToken, [("@remote", _alias), .. arguments])
            .ConfigureAwait(false);
        if (result is null || Convert.ToInt64(result, CultureInfo.InvariantCulture) != 0)
            throw new FederationHistoryException("remote_unavailable");
    }

    /// <summary>Runs a parameterized native query against the configuration-bound database.</summary>
    internal static async Task<object?> ScalarAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken,
        params (string Name, string Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters)
            command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }
}