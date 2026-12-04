using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the approved pinned-source experiment when native committed schema artifacts are unavailable.</summary>
/// <remarks>
/// 2026-12-04 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
/// Shares the same native assertions through the platform owner.
/// 2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228.
/// Records original alternatives, independent source refs and rebuilt bytes alongside raw artifact absence.</remarks>
internal static class Phase0Task006RetentionSchemaRecovery
{
    private const string ReadAlternatives = "SELECT base_schema,our_schema,their_schema,description FROM dolt_schema_conflicts";

    /// <summary>Reconstructs the exact schema alternatives from independently re-read immutable source commits.</summary>
    /// <param name="owner">Exact originally leased or reopened store.</param><param name="online">Whether SQL is serving.</param>
    /// <param name="raw">Immutable candidate projection with measured missing artifact.</param>
    /// <param name="runner">Pinned stock CLI for a stopped store.</param><param name="pins">Original source commit pins.</param>
    /// <param name="originalCsv">Full raw native alternatives observed before experimental private commit.</param>
    /// <param name="frames">Durable evidence collection.</param>
    /// <returns>Candidate projection with the reconstructed artifact for the fallback experiment's semantic assertion.</returns>
    internal static Phase0RetainedObject Recover(IPhase0Task006RetentionStore owner, bool online, Phase0RetainedObject raw,
        Phase0Task006ReviewTransport runner, IReadOnlyDictionary<string, string> pins, string originalCsv, List<object> frames)
    {
        var observer = new Phase0Task006RetentionReadback(owner, runner, online, frames);
        var refs = observer.ReadRefs();
        var sourceRefs = new[] { "base", "local", "incoming" }.Select(Phase0ReviewTransportContract.Ref).ToArray();
        foreach (var name in sourceRefs) Assert.Equal(pins[name], refs[name]);
        var local = sourceRefs[1]["refs/heads/".Length..];
        var incoming = sourceRefs[2]["refs/heads/".Length..];
        var mergeBase = Assert.Single(Assert.Single(observer.Query("main", $"SELECT DOLT_MERGE_BASE('{local}','{incoming}') AS merge_base")));
        Assert.Equal(pins[sourceRefs[0]], mergeBase);
        var localHash = pins[sourceRefs[1]];
        var scratch = "b6-reconstruction-" + Guid.NewGuid().ToString("N");
        var merge = "SET SESSION dolt_allow_commit_conflicts=1; START TRANSACTION; "
            + $"CALL DOLT_MERGE('--no-commit','--no-ff','{incoming}');";
        var rebuilt = online ? ReadOnline(owner, scratch, localHash, merge) : ReadOffline(owner, runner, scratch, localHash, merge);

        var after = observer.ReadRefs();
        Assert.Equal(refs.OrderBy(pair => pair.Key, StringComparer.Ordinal), after.OrderBy(pair => pair.Key, StringComparer.Ordinal));
        var original = ReadRawCsv(originalCsv);
        var originalBytes = JsonSerializer.SerializeToUtf8Bytes(original);
        var rebuiltBytes = JsonSerializer.SerializeToUtf8Bytes(rebuilt);
        Assert.Equal(originalBytes, rebuiltBytes);
        frames.Add(new { stage = "pinnedSourceSchemaReconstruction", owner.Repository, online, refs, mergeBase, original, rebuilt,
            originalSha256 = Convert.ToHexString(SHA256.HashData(originalBytes)),
            rebuiltSha256 = Convert.ToHexString(SHA256.HashData(rebuiltBytes)) });
        return raw with { Artifacts = [Phase0Task006RetentionReadback.ProjectSchema(rebuilt)] };
    }

    /// <summary>Reads the exact alternatives in one transaction on a newly created private branch.</summary>
    private static string[] ReadOnline(IPhase0Task006RetentionStore owner, string scratch, string localHash, string merge)
    {
        using (var control = owner.ReadSql("main"))
            Execute(control, $"CALL DOLT_BRANCH('{scratch}','{localHash}')");
        try
        {
            using var session = owner.ReadSql(scratch);
            using var read = session.CreateCommand();
            read.CommandText = "SELECT HASHOF('HEAD')";
            Assert.Equal(localHash, Assert.IsType<string>(read.ExecuteScalar()));
            Execute(session, merge);
            read.CommandText = ReadAlternatives;
            string[] rebuilt;
            using (var values = read.ExecuteReader())
            {
                Assert.True(values.Read());
                rebuilt = Enumerable.Range(0, values.FieldCount).Select(values.GetString).ToArray();
                Assert.False(values.Read());
            }
            Execute(session, "ROLLBACK");
            return rebuilt;
        }
        finally
        {
            using var control = owner.ReadSql("main");
            Execute(control, $"CALL DOLT_BRANCH('-D','{scratch}')");
        }
    }

    /// <summary>Runs the same private read under the full exclusive stopped-store lease.</summary>
    private static string[] ReadOffline(IPhase0Task006RetentionStore owner, Phase0Task006ReviewTransport runner,
        string scratch, string localHash, string merge)
    {
        using var held = owner.LeaseOffline();
        _ = runner.LocalAsync(owner.Repository, "branch", scratch, localHash).GetAwaiter().GetResult();
        try
        {
            var database = Path.GetFileName(owner.Repository);
            var csv = runner.LocalAsync(owner.Repository, "sql", "-r", "csv", "-q",
                $"USE `{database}/{scratch}`; SELECT HASHOF('HEAD') AS reconstruction_head; {merge} {ReadAlternatives}; ROLLBACK")
                .GetAwaiter().GetResult();
            Assert.Contains("reconstruction_head\n" + localHash, csv.Replace("\r", ""), StringComparison.Ordinal);
            return ReadRawCsv(csv);
        }
        finally
        {
            _ = runner.LocalAsync(owner.Repository, "branch", "-D", scratch).GetAwaiter().GetResult();
        }
    }

    /// <summary>Parses the exact multiline schema alternatives from the native ordered CSV result.</summary>
    private static string[] ReadRawCsv(string csv)
    {
        const string header = "base_schema,our_schema,their_schema,description";
        var start = csv.IndexOf(header, StringComparison.Ordinal);
        Assert.True(start >= 0, "The raw native schema-alternatives result was unavailable.");
        using var result = new TextFieldParser(new StringReader(csv[start..])) { TrimWhiteSpace = false };
        result.SetDelimiters(",");
        Assert.Equal(header.Split(','), result.ReadFields());
        var values = Assert.IsType<string[]>(result.ReadFields());
        Assert.Equal(4, values.Length);
        Assert.All(values, value => Assert.False(string.IsNullOrWhiteSpace(value)));
        return values;
    }

    /// <summary>Executes a transaction or branch operation only on the supplied owned native SQL session.</summary>
    private static void Execute(MySqlConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}