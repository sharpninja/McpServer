using System.Globalization;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Verifies project archive restoration on a separately owned pinned native Dolt process.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-014; TEST-MCP-235. Uses distinct source and restore servers.</remarks>
[Trait("Category", "Integration")]
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class Phase3RecoveryArchiveTests
{
    /// <summary>Retains both local refs, their parent commits, and distinct staged and working changes.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    [Fact]
    public async Task RestoresAllRefsAndDirtyRootsWithoutCommittingSource()
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new DoltNativeMigrationProbe();
        var restorePortText = Environment.GetEnvironmentVariable("QBRAIN_PHASE3_RECOVERY_RESTORE_DOLT_PORT");
        Assert.True(uint.TryParse(restorePortText, NumberStyles.None, CultureInfo.InvariantCulture, out var restorePort)
            && restorePort is >= 1024 and <= 65535, "Phase 3 recovery needs a separately owned pinned Dolt restore process.");
        Assert.NotEqual(new MySqlConnectionStringBuilder(source.ConnectionString).Port, restorePort);
        var restore = new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1", Port = restorePort, UserID = "root", Pooling = false,
        };
        await using (var verifier = new MySqlConnection(restore.ConnectionString))
        {
            await verifier.OpenAsync(token);
            Assert.Equal("2.7.4", await ReadSqlAsync(verifier, "SELECT DOLT_VERSION()", token));
        }

        const string featureName = "feature/unpublished";
        var root = Directory.CreateTempSubdirectory("qbrain-phase3-recovery-archive-");
        try
        {
            var route = new FederationProjectRoute(Guid.NewGuid(), "LG", "fixture-owner", root.FullName,
                "phase3", "main", source.ConnectionString);
            string seed;
            string mainHead;
            string mainRoot;
            string featureHead;
            string featureRoot;
            string staged;
            string working;
            await using (var writer = new MySqlConnection(source.ConnectionString))
            {
                await writer.OpenAsync(token);
                await ReadSqlAsync(writer, "CREATE TABLE ArchiveFixture (Id INT PRIMARY KEY, Title VARCHAR(80))", token);
                await ReadSqlAsync(writer, "INSERT INTO ArchiveFixture VALUES (1, 'baseline')", token);
                seed = await CommitAsync(writer, "fixture seed", token);
                await ReadSqlAsync(writer, "UPDATE ArchiveFixture SET Title = 'accepted' WHERE Id = 1", token);
                mainHead = await CommitAsync(writer, "fixture main", token);
                mainRoot = await ReadSqlAsync(writer, "SELECT DOLT_HASHOF_DB('HEAD')", token);
                await ReadSqlAsync(writer, "CALL DOLT_CHECKOUT('-b', 'feature/unpublished')", token);
                await ReadSqlAsync(writer, "UPDATE ArchiveFixture SET Title = 'unpublished' WHERE Id = 1", token);
                featureHead = await CommitAsync(writer, "fixture unpublished", token);
                featureRoot = await ReadSqlAsync(writer, "SELECT DOLT_HASHOF_DB('HEAD')", token);
                await ReadSqlAsync(writer, "UPDATE ArchiveFixture SET Title = 'staged draft' WHERE Id = 1", token);
                await ReadSqlAsync(writer, "CALL DOLT_ADD('ArchiveFixture')", token);
                staged = await ReadSqlAsync(writer, "SELECT DOLT_HASHOF_DB('STAGED')", token);
                await ReadSqlAsync(writer, "UPDATE ArchiveFixture SET Title = 'working draft' WHERE Id = 1", token);
                working = await ReadSqlAsync(writer, "SELECT DOLT_HASHOF_DB('WORKING')", token);
            }
            Assert.Matches("^[0-9a-v]{32}$", mainHead);
            Assert.Matches("^[0-9a-v]{32}$", featureHead);
            Assert.NotEqual(featureRoot, staged);
            Assert.NotEqual(staged, working);

            var boundary = await FederationRecoveryDoltArchive.InspectAsync(route, token);
            Assert.Equal(new[] { featureName, "main" }, boundary.Select(branch => branch.Branch));
            var archivePath = Path.Combine(root.FullName, "archive");
            var receipt = await FederationRecoveryDoltArchive.CaptureAsync(route, archivePath, restore.ConnectionString,
                boundary, token);
            Assert.Equal(archivePath, receipt.Path);
            Assert.Matches("^[0-9A-F]{64}$", receipt.Sha256);
            Assert.NotEmpty(Directory.GetFiles(archivePath, "*", SearchOption.AllDirectories));
            Assert.Equal(new[] { featureName, "main" }, receipt.Branches.Select(branch => branch.Branch));
            var feature = receipt.Branches[0];
            Assert.Equal(featureHead, feature.Head);
            Assert.Equal(featureRoot, feature.CommittedRoot);
            Assert.Equal(staged, feature.StagedRoot);
            Assert.Equal(working, feature.WorkingRoot);
            Assert.Equal(new[] { mainHead }, feature.Parents);
            var main = receipt.Branches[1];
            Assert.Equal(mainHead, main.Head);
            Assert.Equal(mainRoot, main.CommittedRoot);
            Assert.Equal(mainRoot, main.StagedRoot);
            Assert.Equal(mainRoot, main.WorkingRoot);
            Assert.Equal(new[] { seed }, main.Parents);
            Assert.True(FederationRecoveryDoltArchive.Matches(boundary,
                await FederationRecoveryDoltArchive.InspectAsync(route, token)));

            var incomplete = Path.Combine(root.FullName, "incomplete");
            var missingBranch = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                FederationRecoveryDoltArchive.CaptureAsync(route, incomplete, restore.ConnectionString,
                    [boundary[1]], token));
            Assert.Equal("migration_verification_failed", missingBranch.Message);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Commits only test arrangement and independently reads the established fixture head.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task<string> CommitAsync(MySqlConnection connection, string message, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "CALL DOLT_COMMIT('-Am', @message)";
        command.Parameters.AddWithValue("@message", message);
        await command.ExecuteScalarAsync(token);
        return await ReadSqlAsync(connection, "SELECT DOLT_HASHOF('HEAD')", token);
    }

    /// <summary>Executes fixture SQL on a private source or verifier connection.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task<string> ReadSqlAsync(MySqlConnection connection, string sql, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(token), CultureInfo.InvariantCulture) ?? "";
    }
}