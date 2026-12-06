using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Verifies the project catalog and branch whenever EF leases a native connection.</summary>
/// <remarks>2026-12-06: FR-MCP-177 ac-PooledConnectionDoesNotLeakBranch; TR-MCP-FEDERATION-004;
/// TEST-MCP-225. A stale pooled session fails before an application query can see its rows.
/// </remarks>
internal sealed class DoltProjectConnectionGuard(string database, FederationBranchScope scope) : DbConnectionInterceptor
{
    /// <inheritdoc />
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = CreateProbe(connection);
        using var reader = command.ExecuteReader();
        Verify(reader.Read(), reader);
    }

    /// <inheritdoc />
    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await using var command = CreateProbe(connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var hasRow = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        Verify(hasRow, reader);
    }

    /// <summary>Reads branch and catalog identity from the server in the current SQL session.</summary>
    private static DbCommand CreateProbe(DbConnection connection)
    {
        var command = connection.CreateCommand();
        command.CommandText = "SELECT ACTIVE_BRANCH(), DATABASE()";
        return command;
    }

    /// <summary>Accepts the exact branch and either native representation of the same catalog.</summary>
    private void Verify(bool hasRow, DbDataReader reader)
    {
        if (hasRow && !reader.IsDBNull(0) && !reader.IsDBNull(1))
        {
            var actualDatabase = reader.GetString(1);
            if (string.Equals(scope.Branch, reader.GetString(0), StringComparison.Ordinal) &&
                (string.Equals(actualDatabase, database, StringComparison.Ordinal) ||
                    string.Equals(actualDatabase, string.Concat(database, "/", scope.Branch), StringComparison.Ordinal)))
                return;
        }

        throw new InvalidOperationException("Dolt did not open the enrolled project and branch.");
    }
}
