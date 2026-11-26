using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Measures a Dolt-native project archive round trip through two separately owned processes.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains,
/// TR-MCP-FEDERATION-014 and TEST-MCP-235. The focused fixture measures exact history, dirty
/// working sets, and native typed rows. The approved all-domain, control, outbox, identity and
/// recovery verification contracts require additional bindings.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeArchiveTests(ITestOutputHelper output)
{
    /// <summary>The separately ready restore process's Nuke ownership receipt.</summary>
    private const string RestoreOwnershipVariable = "QBRAIN_PHASE0_TASK006_DOLT_RESTORE_OWNERSHIP";

    /// <summary>The caller-owned retained evidence directory, outside the native fixture's runtime tree.</summary>
    private const string ArchiveRootVariable = "QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT";

    private readonly Phase0Task006NativeSql _sql = new(output);

    /// <summary>Restores branch history and typed rows from the native archive, including an unpublished feature draft.</summary>
    /// <param name="dirtyFeature">Whether the feature carries an uncommitted edit and typed values.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackupRestoresSameBranchHistoryAndWorkingSetInIndependentDoltProcess(bool dirtyFeature)
    {
        const string originalDatabase = "archive";
        const string restoreControlDatabase = "restorecontrol";
        const string originalTitle = "feature version";
        const string dirtyTitle = "draft";
        var sourceStores = Phase0Task006NativeSql.OpenOwnedStores();
        var restoreStores = Phase0Task006NativeSql.OpenOwnedStores(RestoreOwnershipVariable);
        var root = Environment.GetEnvironmentVariable(ArchiveRootVariable);
        Assert.False(string.IsNullOrWhiteSpace(root), $"Supply a retained evidence directory with {ArchiveRootVariable}.");
        Assert.True(Path.IsPathFullyQualified(root), "The evidence root must be absolute.");
        var archive = Directory.CreateDirectory(Path.Combine(root, "b8-archive-" + Guid.NewGuid().ToString("N")));
        var archiveUri = new Uri(archive.FullName).AbsoluteUri;

        sourceStores.CreateDoltDatabase(originalDatabase);
        restoreStores.CreateDoltDatabase(restoreControlDatabase);
        using var source = sourceStores.OpenDolt(originalDatabase);
        using var installer = restoreStores.OpenDolt(restoreControlDatabase);
        var sourcePort = new MySqlConnectionStringBuilder(source.ConnectionString).Port;
        var targetPort = new MySqlConnectionStringBuilder(installer.ConnectionString).Port;
        Assert.NotEqual(sourcePort, targetPort);
        output.WriteLine(JsonSerializer.Serialize(new { sourcePort, targetPort, archive = archive.FullName }));

        _sql.Read(source, "CREATE TABLE todos (id varchar(64) NOT NULL PRIMARY KEY, title varchar(256) NOT NULL, amount decimal(18,4) NOT NULL, timestamp_text varchar(33) NOT NULL, notes text NULL, payload varbinary(32) NOT NULL)");
        _sql.Read(source, "INSERT INTO todos VALUES ('T1','seed',12.3400,'2026-11-17T00:00:00.1234567+00:00',NULL,X'00017FFF'), ('T2','base',-2.0000,'2026-11-17T00:00:00.1234567+00:00','',X'FFAB00')");
        var common = _sql.Commit(source, "C0");
        _sql.Read(source, "CALL DOLT_BRANCH('feature/unpublished', 'main')");
        _sql.Read(source, "UPDATE todos SET title='main version' WHERE id='T1'");
        var mainHead = _sql.Commit(source, "A1");
        string featureHead;
        using (var featureWriter = sourceStores.OpenDolt(originalDatabase))
        {
            _sql.Read(featureWriter, "CALL DOLT_CHECKOUT('feature/unpublished')");
            _sql.Read(featureWriter, "UPDATE todos SET title=@p0 WHERE id='T2'", originalTitle);
            featureHead = _sql.Commit(featureWriter, "F1");
            if (dirtyFeature)
            {
                _sql.Read(featureWriter, "UPDATE todos SET title=@p0, notes=@p1 WHERE id='T2'", dirtyTitle, "Ångström 文");
            }
        }

        // Observe both unchanged refs after the final writer has closed. The archive operation has no competing fixture writer.
        BranchFacts sourceFeature;
        using (var featureReader = sourceStores.OpenDolt(originalDatabase))
        {
            _sql.Read(featureReader, "CALL DOLT_CHECKOUT('feature/unpublished')");
            sourceFeature = Inspect(featureReader);
        }

        var sourceMain = Inspect(source);
        Assert.Equal(mainHead, sourceMain.Head);
        Assert.Equal(featureHead, sourceFeature.Head);
        Assert.Equal(sourceFeature.CommittedRoot, sourceFeature.StagedRoot);
        Assert.Equal(dirtyFeature, sourceFeature.CommittedRoot != sourceFeature.WorkingRoot);
        Assert.Equal(sourceMain.CommittedRoot, sourceMain.WorkingRoot);
        var beforeRefs = ReadRefs(source);
        var sourceParents = ReadParents(source, mainHead);
        Assert.Equal(new[] { common }, sourceParents);
        Assert.Equal("0", Convert.ToString(Assert.Single(Assert.Single(_sql.Read(source, "CALL DOLT_BACKUP('sync-url', @p0)", archiveUri).Single())), System.Globalization.CultureInfo.InvariantCulture));

        var archiveFiles = Directory.EnumerateFiles(archive.FullName, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(file => new { path = Path.GetRelativePath(archive.FullName, file), sha256 = HashFile(file) }).ToArray();
        Assert.NotEmpty(archiveFiles);
        output.WriteLine(JsonSerializer.Serialize(new { archiveFiles }));
        var restoredName = "task006_restore_" + Guid.NewGuid().ToString("N");
        Assert.Equal("0", Convert.ToString(Assert.Single(Assert.Single(_sql.Read(installer, "CALL DOLT_BACKUP('restore', @p0, @p1)", archiveUri, restoredName).Single())), System.Globalization.CultureInfo.InvariantCulture));
        installer.Close();

        using var restored = restoreStores.OpenDolt(null);
        restored.ChangeDatabase(restoredName);
        Assert.Equal(sourceMain, Inspect(restored));
        Assert.Equal(sourceParents, ReadParents(restored, mainHead));
        Assert.Equal(beforeRefs, ReadRefs(restored));

        _sql.Read(restored, "CALL DOLT_CHECKOUT('feature/unpublished')");
        Assert.Equal(sourceFeature, Inspect(restored));
        Assert.Equal(new[] { common }, ReadParents(restored, featureHead));
        var observed = Assert.Single(_sql.Read(restored, "SELECT title, amount, timestamp_text, notes, HEX(payload) FROM todos WHERE id='T2'").Single());
        Assert.Equal(new object?[] { dirtyFeature ? dirtyTitle : originalTitle, -2.0000m,
            "2026-11-17T00:00:00.1234567+00:00", dirtyFeature ? "Ångström 文" : "", "FFAB00" }, observed);
        Assert.Equal(sourceMain, Inspect(source));
        Assert.Equal(beforeRefs, ReadRefs(source));
        Assert.All(archiveFiles, file => Assert.Equal(file.sha256, HashFile(Path.Combine(archive.FullName, file.path))));
    }

    /// <summary>Reads the physical roots and a stable typed projection of the active native branch.</summary>
    /// <param name="connection">The independently selected native reader.</param>
    /// <returns>Native branch evidence without file-path or fixture-symbol normalization.</returns>
    private BranchFacts Inspect(MySqlConnection connection) => new(
        _sql.Cell(connection, "SELECT HASHOF('HEAD')"),
        _sql.Cell(connection, "SELECT DOLT_HASHOF_DB('HEAD')"),
        _sql.Cell(connection, "SELECT DOLT_HASHOF_DB('WORKING')"),
        _sql.Cell(connection, "SELECT DOLT_HASHOF_DB('STAGED')"),
        JsonSerializer.Serialize(_sql.Read(connection, "SELECT id, title, amount, timestamp_text, notes, payload FROM todos ORDER BY id").Single()));

    /// <summary>Reads every selected native ref and hash in deterministic order.</summary>
    /// <param name="connection">The independently selected native reader.</param>
    /// <returns>The exact native branch list and hashes.</returns>
    private string ReadRefs(MySqlConnection connection) =>
        JsonSerializer.Serialize(_sql.Read(connection, "SELECT name, hash FROM dolt_branches ORDER BY name").Single());

    /// <summary>Reads the direct native history parents in parent order.</summary>
    /// <param name="connection">The branch-aware native observer.</param>
    /// <param name="head">The exact acquired child commit hash.</param>
    /// <returns>The native parent hashes.</returns>
    private string[] ReadParents(MySqlConnection connection, string head) =>
        _sql.Read(connection, "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0 ORDER BY parent_index", head)
            .Single().Select(row => Assert.IsType<string>(Assert.Single(row))).ToArray();

    /// <summary>Hashes a stable retained archive file without altering it.</summary>
    /// <param name="path">The full file path under the newly provisioned archive directory.</param>
    /// <returns>The SHA256 of the retained archive bytes.</returns>
    private static string HashFile(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    /// <summary>Native heads, physical roots and typed row evidence for an inspected branch.</summary>
    /// <param name="Head">The Dolt commit hash.</param>
    /// <param name="CommittedRoot">The committed table root.</param>
    /// <param name="WorkingRoot">The working root, including any unpublished draft.</param>
    /// <param name="StagedRoot">The staged root.</param>
    /// <param name="TypedRows">The native typed rows in key order.</param>
    private sealed record BranchFacts(string Head, string CommittedRoot, string WorkingRoot, string StagedRoot, string TypedRows);
}