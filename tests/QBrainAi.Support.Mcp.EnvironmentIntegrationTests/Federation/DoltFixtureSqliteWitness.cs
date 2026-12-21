using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation;

/// <summary>Creates the standalone SQLite byte witness shared by the disposable Nuke tests.</summary>
/// <remarks>2026-12-20: FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. Keep the witness outside all peer storage.</remarks>
internal static class DoltFixtureSqliteWitness
{
    /// <summary>Creates an independent local SQLite project and records the initial physical byte fingerprints.</summary>
    /// <param name="directory">The witness directory beside, and outside, the peer fixture.</param>
    /// <returns>Initial mapping and SQLite fingerprints.</returns>
    internal static Dictionary<string, string> Seed(string directory)
    {
        const string databaseName = "unrelated.sqlite";
        const string providerName = "provider.json";
        var database = Path.Combine(directory, databaseName);
        var provider = Path.Combine(directory, providerName);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE workspace_witness (value TEXT NOT NULL); INSERT INTO workspace_witness VALUES ('unrelated SQLite project');";
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        File.WriteAllBytes(provider, JsonSerializer.SerializeToUtf8Bytes(new
        {
            projectId = "FED-ATLAS-UNRELATED",
            provider = "SQLite",
            dataSource = databaseName
        }));
        return Snapshot(directory);
    }

    /// <summary>Reads byte fingerprints without opening or changing the unrelated project.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Compare the same witness across process replacement.</remarks>
    internal static Dictionary<string, string> Snapshot(string directory) =>
        new[] { "provider.json", "unrelated.sqlite" }.ToDictionary(
            name => name,
            name => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory, name)))),
            StringComparer.Ordinal);
}
