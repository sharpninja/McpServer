using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Opens the verified disposable Task006 stores and retains actual SQL observations.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B6/B7; FR-MCP-180/186, TR-MCP-FEDERATION-007/013 and
/// TEST-MCP-228/234. The evidence belongs to the calling xUnit case and is preserved in its Nuke TRX.</remarks>
internal sealed class Phase0Task006NativeSql(ITestOutputHelper output)
{
    /// <summary>The ready ownership receipt exported by the Nuke caller.</summary>
    private const string OwnershipVariable = "QBRAIN_PHASE0_TASK006_DOLT_OWNERSHIP";

    /// <summary>Opens the ownership-verified store factory for this case.</summary>
    /// <param name="ownershipVariable">Environment variable for the selected source or distinct restore owner.</param>
    /// <returns>The factory with scenario-owned database and control paths.</returns>
    internal static Phase0Task004NativeStateStore OpenOwnedStores(string ownershipVariable = OwnershipVariable)
    {
        var ownership = Environment.GetEnvironmentVariable(ownershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), $"Supply the ready Nuke ownership receipt with {ownershipVariable}.");
        return new Phase0Task004NativeStateStore(ownership);
    }

    /// <summary>Creates the named fixture commit and reads the resulting native head.</summary>
    /// <param name="connection">The fixture writer connection.</param>
    /// <param name="message">The fixed fixture revision label.</param>
    /// <returns>The current Dolt commit hash.</returns>
    internal string Commit(MySqlConnection connection, string message)
    {
        Read(connection, "CALL DOLT_ADD('-A')");
        Read(connection, $"CALL DOLT_COMMIT('-m', '{message}')");
        return Cell(connection, "SELECT HASHOF('HEAD')");
    }

    /// <summary>Returns one scalar cell from the recorded SQL result.</summary>
    /// <param name="connection">The connection on which to query.</param>
    /// <param name="sql">The fixed single-cell observation command.</param>
    /// <returns>The cell value under invariant conversion.</returns>
    internal string Cell(MySqlConnection connection, string sql) =>
        Convert.ToString(Assert.Single(Assert.Single(Read(connection, sql).Single())),
            CultureInfo.InvariantCulture) ?? throw new InvalidOperationException("Expected a populated SQL result.");

    /// <summary>Executes a fixed fixture SQL statement and records all result sets or the native failure.</summary>
    /// <param name="connection">The connection on which to execute the statement.</param>
    /// <param name="sql">The fixed fixture SQL statement.</param>
    /// <param name="values">Native command parameters in SQL identifier order.</param>
    /// <returns>The ordered native result sets.</returns>
    internal IReadOnlyList<List<object?[]>> Read(MySqlConnection connection, string sql, params object?[] values)
    {
        try
        {
            using var command = Phase0Task004NativeStateStore.Command(connection, sql, values);
            using var reader = command.ExecuteReader();
            var sets = new List<List<object?[]>>();
            var columns = new List<string[]>();
            do
            {
                columns.Add(Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray());
                var rows = new List<object?[]>();
                while (reader.Read())
                {
                    rows.Add(ReadRow(reader));
                }

                sets.Add(rows);
            } while (reader.NextResult());

            output.WriteLine(JsonSerializer.Serialize(new { sql, values, columns, sets }));
            return sets;
        }
        catch (MySqlException error)
        {
            output.WriteLine(JsonSerializer.Serialize(new { sql, values, error.Number, error.SqlState, error.Message }));
            throw;
        }
    }

    /// <summary>Reads native values and preserves SQL null as JSON null in the receipt.</summary>
    /// <param name="reader">A reader positioned on an observed row.</param>
    /// <returns>The values in native column order.</returns>
    private static object?[] ReadRow(DbDataReader reader) =>
        Enumerable.Range(0, reader.FieldCount).Select(index => reader.IsDBNull(index) ? null : reader.GetValue(index)).ToArray();
}